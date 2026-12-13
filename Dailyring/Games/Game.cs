namespace Dailyring;

public enum Outcome { CheckedIn, AlreadyDone, NeedsLogin, NeedsUser, Failed }

/// <param name="Reward">Today's reward, e.g. "×20 Primogems", when the page shows it.</param>
/// <param name="Extra">A short note for the card, e.g. "day 13".</param>
public sealed record CheckInResult(Outcome Outcome, string Detail, string? Reward = null, string? Extra = null)
{
    public bool IsSuccess => Outcome is Outcome.CheckedIn or Outcome.AlreadyDone;
}

/// <summary>One site the app checks in on. Each game drives its own real web page.</summary>
public abstract class Game
{
    public abstract string Id { get; }
    public abstract string Name { get; }
    public abstract string Subtitle { get; }
    public abstract string PageUrl { get; }

    /// <summary>Start menu shortcut names of the installed game, used to show its real icon.</summary>
    public abstract string[] ShortcutNames { get; }

    /// <summary>When the reward comes back, for the card's footer: "Resets 01:00", "Checked daily 04:05".</summary>
    public abstract string ResetDescription { get; }

    /// <summary>Who the game's page belongs to, in "You're signed out of …" (HoYoLAB, the shop).</summary>
    public abstract string SiteName { get; }

    /// <summary>One line for onboarding: what you get each day.</summary>
    public abstract string RewardBlurb { get; }

    /// <summary>One line for onboarding: where to click on the page to sign in.</summary>
    public abstract string SignInHint { get; }

    /// <summary>
    /// Whether you're signed in, judged from the game's page that's open right now.
    /// Null when it can't tell yet (another page is open, or it's still loading).
    /// </summary>
    public abstract Task<bool?> IsSignedInAsync(PageDriver page);

    /// <summary>
    /// Whether a sign-in is saved, from the names of the browser's cookies alone (values are never read).
    /// Null when this game can't tell that way.
    /// </summary>
    public virtual Task<bool?> HasSavedSignInAsync(Microsoft.Web.WebView2.Core.CoreWebView2CookieManager cookies) =>
        Task.FromResult<bool?>(null);

    /// <summary>Settings: what the switch does ("Check in every day").</summary>
    public abstract string SettingsLine { get; }

    /// <summary>Settings: whose sign-in it is ("HoYoLAB account").</summary>
    public abstract string AccountName { get; }

    /// <summary>Sites holding this game's sign-in in the app's browser: cookies on these domains are removed on sign-out.</summary>
    public abstract string[] SignInDomains { get; }

    /// <summary>Pages whose saved data (storage, cache) is cleared on sign-out.</summary>
    public abstract string[] SignInOrigins { get; }

    protected static bool IsOn(PageDriver page, string host) =>
        Uri.TryCreate(page.Web.Source, UriKind.Absolute, out var u) && u.Host.Equals(host, StringComparison.OrdinalIgnoreCase);

    /// <summary>When this game is next due. At or before <paramref name="now"/> means due now.</summary>
    public abstract DateTimeOffset NextDue(GameState state, DateTimeOffset now);

    public abstract Task<CheckInResult> RunAsync(PageDriver page, Action<string> progress);
}

public static class GameCatalog
{
    public static readonly Game Genshin = new GenshinGame();
    public static readonly Game MarvelSnap = new MarvelSnapGame();
    public static readonly Game[] All = [Genshin, MarvelSnap];
}
