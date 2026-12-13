using System.Text.Json;

namespace Dailyring;

/// <summary>
/// HoYoLAB's Genshin Impact daily check-in. Opens the real page and clicks today's reward,
/// then asks the page's own API whether it counted.
/// </summary>
public sealed class GenshinGame : Game
{
    const string ActId = "e202102251931481";
    static readonly TimeSpan ResetZone = TimeSpan.FromHours(8); // HoYoLAB resets at 00:00 UTC+8

    // The page's CSS class names end in a build hash, so match on the stable part.
    const string CalendarSelector = "[class*=\"---sign-item---\"]";
    const string ClaimableSelector = "[class*=\"---sign-wrapper---\"] [class*=\"---actived-day---\"]";

    // The API host the page itself used to load (it has moved before), with a fallback.
    const string ApiBase = """
        ((performance.getEntriesByType('resource').map(e => e.name).find(n => n.includes('/event/sol/home')) || '')
          .split('/event/sol/home')[0] || 'https://sg-act-public-api.hoyolab.com')
        """;

    public override string Id => "genshin";
    public override string Name => "Genshin Impact";
    public override string Subtitle => "HoYoLAB daily check-in";
    public override string SiteName => "HoYoLAB";
    public override string PageUrl => "https://act.hoyolab.com/ys/event/signin-sea-v3/index.html?act_id=" + ActId;
    public override string[] ShortcutNames => ["Genshin Impact"];
    public override string RewardBlurb => "HoYoLAB daily check-in: Primogems, Mora and more every day.";
    public override string SignInHint => "Click any reward on the page to open the HoYoLAB sign-in.";
    public override string SettingsLine => "Check in every day";
    public override string AccountName => "HoYoLAB account";
    public override string[] SignInDomains => ["hoyolab.com"];
    public override string[] SignInOrigins => ["https://act.hoyolab.com", "https://www.hoyolab.com", "https://account.hoyolab.com"];

    public override async Task<bool?> HasSavedSignInAsync(Microsoft.Web.WebView2.Core.CoreWebView2CookieManager cookies) =>
        await HasLoginCookieAsync(cookies);

    // The page's own requests whose answers the check reads.
    const string InfoPath = "/event/sol/info", HomePath = "/event/sol/home", SignPath = "/event/sol/sign";

    /// <summary>Used while you sign in during setup: looks only at this PC's cookie jar, so it sends nothing.</summary>
    public override async Task<bool?> IsSignedInAsync(PageDriver page)
    {
        if (!IsOn(page, "act.hoyolab.com")) return null;
        if (!await page.EvalAsync<bool>($"!!document.querySelector('{CalendarSelector}')")) return null;
        return await HasLoginCookieAsync(page.Web.CookieManager);
    }

    public override string ResetDescription
    {
        get
        {
            var local = new DateTimeOffset(2000, 1, 3, 0, 0, 0, ResetZone).ToLocalTime();
            return $"Resets {local:HH:mm}";
        }
    }

    static DateTimeOffset LastReset(DateTimeOffset now)
    {
        var t = now.ToOffset(ResetZone);
        return new DateTimeOffset(t.Year, t.Month, t.Day, 0, 0, 0, ResetZone);
    }

    public override DateTimeOffset NextDue(GameState s, DateTimeOffset now)
    {
        var reset = LastReset(now);
        return s.LastSuccessUtc is { } ok && ok >= reset ? reset.AddDays(1) : now;
    }

    sealed record Info(bool LoggedIn, bool IsSigned, int TotalDays);

    /// <summary>
    /// Opens the page like a browser and reads the answers the page itself gets (your status, the reward list,
    /// the claim result). The app only asks HoYoLAB itself if the page's own answer never shows up.
    /// </summary>
    public override async Task<CheckInResult> RunAsync(PageDriver page, Action<string> progress)
    {
        using var watch = new ResponseWatch(page.Web, InfoPath, HomePath, SignPath);
        int ownRequests = 0;

        progress("Opening the check-in page…");
        if (!await page.NavigateAsync(PageUrl, TimeSpan.FromSeconds(45)))
            return new(Outcome.Failed, "The check-in page didn't load. Check your internet connection.");

        if (!await page.WaitForAsync($"!!document.querySelector('{CalendarSelector}')", TimeSpan.FromSeconds(30)))
            return new(Outcome.Failed, "The page loaded, but the reward calendar never appeared.");

        progress("Checking today's status…");
        // A signed-in page asks for your status as it loads; a signed-out page doesn't, so then ask ourselves.
        var info = ParseInfo(await watch.WaitAsync(InfoPath, TimeSpan.FromSeconds(5)));
        if (info is null)
        {
            ownRequests++;
            info = ParseInfo(await page.FetchJsonAsync($"{ApiBase} + '{InfoPath}?lang=en-us&act_id={ActId}'"));
        }

        if (info is { LoggedIn: false } || (info is null && !await HasLoginCookieAsync(page.Web.CookieManager)))
            return Done(new(Outcome.NeedsLogin, "You're signed out of HoYoLAB."));
        if (info is { IsSigned: true })
            return Done(new(Outcome.AlreadyDone, "Already claimed today.", await RewardAsync(info), $"day {info.TotalDays}"));

        progress("Claiming today's reward…");
        int before = watch.Seq;
        bool clicked = await page.EvalAsync<bool>(
            $"(() => {{ const el = document.querySelector('{ClaimableSelector}'); if (!el) return false; el.click(); return true; }})()");

        if (!clicked)
        {
            return Done(info is null
                ? new(Outcome.AlreadyDone, "Nothing left to claim today (judged from the page).")
                : new(Outcome.NeedsUser, "Couldn't find today's reward on the page. Open the browser to claim it."));
        }

        // The click makes the page send the claim; its answer says how it went.
        if (await watch.WaitAsync(SignPath, TimeSpan.FromSeconds(15), before) is { } sign)
        {
            var claimed = info is null ? null : info with { IsSigned = true, TotalDays = info.TotalDays + 1 };
            return Done(ReadSign(sign) switch
            {
                SignResult.Claimed => new(Outcome.CheckedIn, "Claimed.",
                    claimed is null ? null : await RewardAsync(claimed), claimed is null ? null : $"day {claimed.TotalDays}"),
                SignResult.AlreadyClaimed => new(Outcome.AlreadyDone, "Already claimed today."),
                SignResult.SignedOut => new(Outcome.NeedsLogin, "You're signed out of HoYoLAB."),
                SignResult.Verify => new(Outcome.NeedsUser, "HoYoLAB wants a verification step. Open the browser to finish the claim."),
                _ => new(Outcome.NeedsUser, "HoYoLAB didn't accept the claim. Open the browser to see why."),
            });
        }

        // The claim's answer never showed up, so ask HoYoLAB for the status ourselves.
        for (int i = 0; i < 10; i++)
        {
            await Task.Delay(1500);
            ownRequests++;
            var after = ParseInfo(await page.FetchJsonAsync($"{ApiBase} + '{InfoPath}?lang=en-us&act_id={ActId}'"));
            if (after is { IsSigned: true })
                return Done(new(Outcome.CheckedIn, "Claimed.", await RewardAsync(after), $"day {after.TotalDays}"));
            if (after is null && !await page.EvalAsync<bool>($"!!document.querySelector('{ClaimableSelector}')"))
                return Done(new(Outcome.CheckedIn, "Claimed (confirmed from the page)."));
        }

        return Done(new(Outcome.NeedsUser, "HoYoLAB didn't confirm the claim. It may want a verification step: open the browser to finish."));

        // Today's reward from the reward list the page loaded; asked for only if the page's copy is missing.
        async Task<string?> RewardAsync(Info i)
        {
            var home = watch.Latest(HomePath);
            if (home is null)
            {
                ownRequests++;
                home = await page.FetchJsonAsync($"{ApiBase} + '{HomePath}?lang=en-us&act_id={ActId}'");
            }
            return RewardFrom(home, i);
        }

        CheckInResult Done(CheckInResult r)
        {
            progress(ownRequests == 0
                ? "Used only the page's own requests."
                : $"Asked HoYoLAB directly {ownRequests} time(s), because the page's own answer was missing.");
            return r;
        }
    }

    enum SignResult { Claimed, AlreadyClaimed, SignedOut, Verify, Other }

    static SignResult ReadSign(JsonElement root)
    {
        if (!root.TryGetProperty("retcode", out var rc) || !rc.TryGetInt32(out int code)) return SignResult.Other;
        if (code is -100 or -101) return SignResult.SignedOut;
        if (code == -5003) return SignResult.AlreadyClaimed; // "Traveler, you've already checked in today"
        if (code != 0) return SignResult.Other;

        // A success can still come with a captcha the page then shows.
        bool risk = root.TryGetProperty("data", out var d) && d.ValueKind == JsonValueKind.Object
            && d.TryGetProperty("gt_result", out var gt) && gt.ValueKind == JsonValueKind.Object
            && gt.TryGetProperty("is_risk", out var r) && r.ValueKind == JsonValueKind.True;
        return risk ? SignResult.Verify : SignResult.Claimed;
    }

    static Info? ParseInfo(JsonElement? json)
    {
        if (json is not { } root || !root.TryGetProperty("retcode", out var rc) || !rc.TryGetInt32(out int code))
            return null;

        string message = root.TryGetProperty("message", out var m) ? m.GetString() ?? "" : "";
        if (code is -100 or -101 || message.Contains("log in", StringComparison.OrdinalIgnoreCase))
            return new Info(false, false, 0);

        if (code != 0 || !root.TryGetProperty("data", out var d) || d.ValueKind != JsonValueKind.Object)
            return null;

        bool signed = d.TryGetProperty("is_sign", out var s) && s.ValueKind == JsonValueKind.True;
        int total = d.TryGetProperty("total_sign_day", out var t) && t.TryGetInt32(out int n) ? n : 0;
        return new Info(true, signed, total);
    }

    /// <summary>Today's reward, from the same reward list the page shows ("×20 Primogems").</summary>
    static string? RewardFrom(JsonElement? json, Info info)
    {
        if (json is not { } root
            || !root.TryGetProperty("data", out var d) || d.ValueKind != JsonValueKind.Object
            || !d.TryGetProperty("awards", out var awards) || awards.ValueKind != JsonValueKind.Array)
            return null;

        int index = info.IsSigned ? info.TotalDays - 1 : info.TotalDays;
        if (index < 0 || index >= awards.GetArrayLength()) return null;

        var a = awards[index];
        string name = a.TryGetProperty("name", out var n) ? n.GetString() ?? "" : "";
        string count = a.TryGetProperty("cnt", out var c) ? c.ToString() : "";
        return string.IsNullOrEmpty(name) ? null : $"×{count} {name}";
    }

    static async Task<bool> HasLoginCookieAsync(Microsoft.Web.WebView2.Core.CoreWebView2CookieManager manager)
    {
        // Only checks that a sign-in cookie exists; its value is never read.
        var cookies = await manager.GetCookiesAsync("https://www.hoyolab.com");
        return cookies.Any(c => c.Name is "ltoken_v2" or "ltuid_v2" or "cookie_token_v2" or "ltoken" or "ltuid");
    }
}
