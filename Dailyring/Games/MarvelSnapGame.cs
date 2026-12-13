using System.Text.Json;

namespace Dailyring;

/// <summary>
/// Marvel Snap's web shop daily free reward (shop.marvelsnap.com, "Free rewards" section).
/// Safety: it only ever clicks a button whose whole label is Free/Claim-like and that shows no price,
/// so it can never start a purchase.
/// </summary>
public sealed class MarvelSnapGame : Game
{
    /// <summary>
    /// The shop's day turns over at 19:00 UTC (its offers rotate then), so check once a day just after.
    /// Even if the free reward resets at some other hour, every 24 hours between two resets contains
    /// exactly one of these checks, so no day's reward is missed.
    /// </summary>
    static readonly TimeSpan DailyCheckUtc = new(19, 5, 0);

    // The shop's own requests whose answers the check reads.
    const string AuthPath = "/api/auth/me", CatalogPath = "/api/catalog";

    public override string Id => "snap";
    public override string Name => "Marvel Snap";
    public override string Subtitle => "Web shop free reward";
    public override string SiteName => "the shop";
    public override string PageUrl => "https://shop.marvelsnap.com/";
    public override string[] ShortcutNames => ["MARVEL SNAP", "Marvel Snap"];
    public override string RewardBlurb => "Web shop free reward: 100 Credits a day.";
    public override string SignInHint => "Click LOG IN at the top of the shop and use your Marvel Snap account.";
    public override string SettingsLine => "Claim the web shop's free reward";
    public override string AccountName => "Marvel Snap account";
    // The shop runs on Xsolla, whose login keeps its own cookies; nothing else in this browser uses Xsolla.
    public override string[] SignInDomains => ["marvelsnap.com", "xsolla.com"];
    public override string[] SignInOrigins => ["https://shop.marvelsnap.com", "https://login.xsolla.com"];

    public override async Task<bool?> IsSignedInAsync(PageDriver page)
    {
        if (!IsOn(page, "shop.marvelsnap.com")) return null;
        if (!await page.EvalAsync<bool>("!!document.querySelector('#free-rewards, header button')")) return null;
        await page.EvalAsync<bool>(Helpers);
        return !await page.EvalAsync<bool>("__dcSnap.signedOut()");
    }
    public override string ResetDescription =>
        $"Checked daily {new DateTimeOffset(2000, 1, 3, 0, 0, 0, TimeSpan.Zero).Add(DailyCheckUtc).ToLocalTime():HH:mm}";

    public override DateTimeOffset NextDue(GameState s, DateTimeOffset now) =>
        s.LastOutcome is Outcome.CheckedIn or Outcome.AlreadyDone && s.LastRunUtc is { } last
            ? NextDailyCheck(last)
            : now;

    static DateTimeOffset NextDailyCheck(DateTimeOffset after)
    {
        var utc = after.ToUniversalTime();
        var t = new DateTimeOffset(utc.Date + DailyCheckUtc, TimeSpan.Zero);
        return t > utc ? t : t.AddDays(1);
    }

    sealed record FreeOffer(int Available, string? Reward);

    /// <summary>The daily free offer in the shop's own catalog answer: how many you can still claim.</summary>
    static FreeOffer? ReadFreeOffer(JsonElement? catalog)
    {
        if (catalog is not { } root || !root.TryGetProperty("offers", out var offers) || offers.ValueKind != JsonValueKind.Array)
            return null;

        foreach (var o in offers.EnumerateArray())
        {
            bool free = o.TryGetProperty("isFree", out var f) && f.ValueKind == JsonValueKind.True;
            string key = o.TryGetProperty("offerKey", out var k) && k.ValueKind == JsonValueKind.String ? k.GetString()! : "";
            if (!free || !key.Contains("daily", StringComparison.OrdinalIgnoreCase)) continue;
            if (!o.TryGetProperty("available", out var a) || !a.TryGetInt32(out int n)) return null;

            // "Contents:\n • 100 Credits\n" becomes "100 Credits".
            string desc = o.TryGetProperty("description", out var d) && d.ValueKind == JsonValueKind.String ? d.GetString()! : "";
            var items = desc.Split('\n').Select(l => l.Trim()).Where(l => l.StartsWith('•')).Select(l => l.TrimStart('•', ' '));
            string reward = string.Join(", ", items);
            return new(n, reward.Length > 0 ? reward : null);
        }
        return null;
    }

    // Shared page helpers, injected once per run.
    const string Helpers = """
        performance.setResourceTimingBufferSize(1000);
        window.__dcSnap = {
          price: /[$€£¥₹₩]|\d[\d,.]*\s*(usd|eur|gbp|jpy|inr)\b/i,
          safe: /^(free!?|claim( now| reward)?!?|collect|redeem)$/i,
          offer() {
            const all = [...document.querySelectorAll('#free-rewards [data-offer-key]')];
            return all.find(o => /daily/i.test(o.dataset.offerKey)) || all[0] || null;
          },
          button(o) { return o ? o.querySelector('button') : null; },
          label(b) { return b ? (b.innerText || b.textContent || '').trim() : ''; },
          claimable(b) {
            const t = this.label(b);
            return !!b && !b.disabled && b.getAttribute('aria-disabled') !== 'true' && this.safe.test(t) && !this.price.test(t);
          },
          signedOut() {
            return [...document.querySelectorAll('header button, [role=banner] button, nav button')]
              .some(b => /^log ?in$/i.test(this.label(b)));
          },
          reward(o) {
            if (!o) return null;
            const n = o.querySelector('h3'), img = o.querySelector('img[alt]');
            return [n && n.textContent.trim(), img && img.alt.trim()].filter(Boolean).join(' ') || null;
          },
          confirmDialog() {
            for (const d of document.querySelectorAll('[role=dialog], [aria-modal=true], .modal, [class*=Modal], [class*=modal]')) {
              if (/cookie/i.test(d.getAttribute('aria-label') || '')) continue;
              const text = d.innerText || '';
              if (this.price.test(text) || /\b(pay|purchase|buy|checkout)\b|card number/i.test(text)) continue;
              const b = [...d.querySelectorAll('button')].find(x => /^(claim|confirm|redeem|collect|ok|okay|got it|continue)!?$/i.test(this.label(x)));
              if (b) return b;
            }
            return null;
          },
          // Everything the check looks at, plus how many requests the page has finished: unchanged means settled.
          settleKey() {
            const o = this.offer();
            return [this.signedOut() ? 'out' : 'in', o ? o.dataset.offerKey : '', this.label(this.button(o)),
                    performance.getEntriesByType('resource').length].join('|');
          }
        };
        true
        """;

    /// <summary>
    /// The shop fills in your own offers after it has loaded your account, so wait until what the check
    /// looks at has stopped changing for a moment. Looking signed out gets the full wait, in case your
    /// account is still loading. Returns how long it took.
    /// </summary>
    static async Task<TimeSpan> WaitUntilSettledAsync(PageDriver page)
    {
        var stableFor = TimeSpan.FromSeconds(1.5);
        var max = TimeSpan.FromSeconds(6);
        var start = DateTime.UtcNow;
        var since = start;
        string? last = null;

        while (DateTime.UtcNow - start < max)
        {
            await Task.Delay(250);
            string? key = await page.EvalAsync<string>("window.__dcSnap ? __dcSnap.settleKey() : null");
            var now = DateTime.UtcNow;
            if (key != last)
            {
                last = key;
                since = now;
            }
            else if (key is not null && !key.StartsWith("out|") && now - since >= stableFor)
            {
                break;
            }
        }
        return DateTime.UtcNow - start;
    }

    public override async Task<CheckInResult> RunAsync(PageDriver page, Action<string> progress)
    {
        using var watch = new ResponseWatch(page.Web, AuthPath, CatalogPath);

        progress("Opening the web shop…");
        if (!await page.NavigateAsync(PageUrl, TimeSpan.FromSeconds(45)))
            return new(Outcome.Failed, "The web shop didn't load. Check your internet connection.");

        if (!await page.WaitForAsync("!!document.querySelector('#free-rewards, header button')", TimeSpan.FromSeconds(30)))
            return new(Outcome.Failed, "The web shop loaded, but its content never appeared.");

        await page.EvalAsync<bool>(Helpers);

        // As it opens, the shop asks who you are and loads its offers. Read those answers first.
        int? auth = await watch.WaitStatusAsync(AuthPath, TimeSpan.FromSeconds(10));
        if (auth is 401 or 403)
            return new(Outcome.NeedsLogin, "You're signed out of the Marvel Snap web shop.");

        var free = auth is 200 ? ReadFreeOffer(await watch.WaitAsync(CatalogPath, TimeSpan.FromSeconds(10))) : null;
        progress(free is null
            ? "The shop's own answers weren't readable; reading the page instead."
            : $"The shop's own answer: signed in, free reward available {free.Available}.");
        if (free is { Available: 0 })
            return new(Outcome.AlreadyDone, "Already claimed.", free.Reward);

        // Otherwise read the page itself, once it has settled.
        var waited = await WaitUntilSettledAsync(page);

        progress($"Checking today's free reward (shop ready after {waited.TotalSeconds:0.0} s)…");
        if (await page.EvalAsync<bool>("__dcSnap.signedOut()"))
            return new(Outcome.NeedsLogin, "You're signed out of the Marvel Snap web shop.");

        if (!await page.EvalAsync<bool>("!!__dcSnap.offer()"))
            return new(Outcome.AlreadyDone, "No free reward on offer right now.");

        string? reward = free?.Reward ?? await page.EvalAsync<string>("__dcSnap.reward(__dcSnap.offer())");
        string label = await page.EvalAsync<string>("__dcSnap.label(__dcSnap.button(__dcSnap.offer()))") ?? "";

        if (!await page.EvalAsync<bool>("__dcSnap.claimable(__dcSnap.button(__dcSnap.offer()))"))
        {
            string shown = string.IsNullOrWhiteSpace(label) ? "" : $" The shop shows \"{label}\".";
            return new(Outcome.AlreadyDone, "Already claimed." + shown, reward);
        }

        progress("Claiming the free reward…");
        await page.EvalAsync<bool>("(() => { const b = __dcSnap.button(__dcSnap.offer()); if (!__dcSnap.claimable(b)) return false; b.click(); return true; })()");

        int confirmations = 0;
        for (int i = 0; i < 15; i++)
        {
            await Task.Delay(1000);
            await page.EvalAsync<bool>(Helpers); // the shop may have re-rendered

            // Some shops ask "Claim?" in a pop-up. Only a price-free pop-up is ever confirmed, at most twice.
            if (confirmations < 2 && await page.EvalAsync<bool>("(() => { const b = __dcSnap.confirmDialog(); if (!b) return false; b.click(); return true; })()"))
            {
                confirmations++;
                continue;
            }

            bool stillClaimable = await page.EvalAsync<bool>("__dcSnap.claimable(__dcSnap.button(__dcSnap.offer()))");
            if (!stillClaimable)
                return new(Outcome.CheckedIn, "Claimed.", reward);
        }

        return new(Outcome.NeedsUser, "The shop didn't confirm the claim. Open the browser to finish it.", reward);
    }
}
