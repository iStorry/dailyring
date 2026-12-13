using System.Text.Json;
using System.Text.Json.Serialization;
using Microsoft.Web.WebView2.Core;
using Microsoft.Windows.AppNotifications;
using Microsoft.Windows.AppNotifications.Builder;

namespace Dailyring;

static class AppPaths
{
    public static readonly string Root =
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Dailyring");

    /// <summary>The built-in browser's own profile: your sign-ins live here (encrypted by Edge/WebView2).</summary>
    public static readonly string BrowserProfile = Path.Combine(Root, "WebView2");

    public static readonly string LogFile = Path.Combine(Root, "log.txt");
    public static readonly string StateFile = Path.Combine(Root, "state.json");
    public static readonly string LockFile = Path.Combine(Root, "run.lock");
}

static class Log
{
    public static void Write(string message)
    {
        try
        {
            Directory.CreateDirectory(AppPaths.Root);
            File.AppendAllText(AppPaths.LogFile, $"{DateTime.Now:yyyy-MM-dd HH:mm:ss}  {message}{Environment.NewLine}");
        }
        catch
        {
            // Logging must never break a check-in.
        }
    }
}

static class Browser
{
    public static Task<CoreWebView2Environment> CreateEnvironmentAsync() =>
        CoreWebView2Environment.CreateWithOptionsAsync(null, AppPaths.BrowserProfile, new CoreWebView2EnvironmentOptions()).AsTask();
}

/// <summary>Makes sure the window and the background task never check in at the same moment.</summary>
static class RunLock
{
    public static IDisposable? TryAcquire()
    {
        try
        {
            Directory.CreateDirectory(AppPaths.Root);
            return new FileStream(AppPaths.LockFile, FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None);
        }
        catch (IOException)
        {
            return null;
        }
    }
}

public sealed class GameState
{
    /// <summary>Chosen during onboarding; only enabled games are checked in.</summary>
    public bool Enabled { get; set; } = true;

    public DateTimeOffset? LastRunUtc { get; set; }
    public DateTimeOffset? LastSuccessUtc { get; set; }
    public Outcome? LastOutcome { get; set; }
    public string? LastDetail { get; set; }
    public string? Reward { get; set; }
    public string? Extra { get; set; }
    public Outcome? NotifiedOutcome { get; set; }
    public int FailStreak { get; set; }

    /// <summary>The days (on this PC's calendar) the reward was claimed, for the card's 7-day strip. Kept for 40 days.</summary>
    public List<DateOnly> ClaimedDays { get; set; } = [];

    public void MarkClaimed(DateTimeOffset whenUtc)
    {
        var day = DateOnly.FromDateTime(whenUtc.ToLocalTime().DateTime);
        if (!ClaimedDays.Contains(day)) ClaimedDays.Add(day);
        ClaimedDays.RemoveAll(d => d < day.AddDays(-40));
        ClaimedDays.Sort();
    }
}

public sealed class AppState
{
    public bool Onboarded { get; set; }
    public Dictionary<string, GameState> Games { get; set; } = [];

    /// <summary>Settings: a Windows notification when a background check needs you (sign in, a step to finish).</summary>
    public bool NotifyWhenNeeded { get; set; } = true;

    /// <summary>Settings: minimizing hides the window to the tray icon instead of the taskbar.</summary>
    public bool MinimizeToTray { get; set; } = true;

    [System.Text.Json.Serialization.JsonIgnore]
    public IEnumerable<Game> EnabledGames => GameCatalog.All.Where(g => For(g.Id).Enabled);
    public DateTimeOffset? LastBackgroundRunUtc { get; set; }
    public string? LastBackgroundSummary { get; set; }

    public GameState For(string id) => Games.TryGetValue(id, out var s) ? s : Games[id] = new GameState();
}

static class StateStore
{
    static readonly JsonSerializerOptions Options = new()
    {
        WriteIndented = true,
        Converters = { new JsonStringEnumConverter() },
    };

    public static AppState Load()
    {
        try
        {
            if (File.Exists(AppPaths.StateFile))
            {
                var state = JsonSerializer.Deserialize<AppState>(File.ReadAllText(AppPaths.StateFile), Options) ?? new AppState();

                // History started with the redesign: seed it from the last claim the app already knew about.
                foreach (var g in state.Games.Values)
                    if (g.ClaimedDays.Count == 0 && g.LastSuccessUtc is { } ok) g.MarkClaimed(ok);
                return state;
            }
        }
        catch (Exception ex)
        {
            Log.Write("Couldn't read state, starting fresh: " + ex.Message);
        }
        return new AppState();
    }

    public static void Save(AppState state)
    {
        Directory.CreateDirectory(AppPaths.Root);
        string tmp = AppPaths.StateFile + ".tmp";
        File.WriteAllText(tmp, JsonSerializer.Serialize(state, Options));
        File.Move(tmp, AppPaths.StateFile, overwrite: true);
    }
}

/// <summary>Signing out of a game, and resetting the whole app, inside the app's own private browser.</summary>
static class Accounts
{
    /// <summary>
    /// Removes the game's saved sign-in: its cookies (matched by domain; values are never read) and its pages'
    /// stored data. Other sites in the browser are untouched. The game then shows as signed out, without a notification.
    /// </summary>
    public static async Task SignOutAsync(CoreWebView2 web, Game game)
    {
        var all = await web.CookieManager.GetCookiesAsync(null);
        int removed = 0;
        foreach (var cookie in all)
        {
            string domain = cookie.Domain.TrimStart('.');
            if (game.SignInDomains.Any(d => domain.Equals(d, StringComparison.OrdinalIgnoreCase)
                                         || domain.EndsWith("." + d, StringComparison.OrdinalIgnoreCase)))
            {
                web.CookieManager.DeleteCookie(cookie);
                removed++;
            }
        }

        foreach (var origin in game.SignInOrigins)
        {
            try
            {
                await web.CallDevToolsProtocolMethodAsync("Storage.clearDataForOrigin",
                    JsonSerializer.Serialize(new { origin, storageTypes = "all" }));
            }
            catch (Exception ex)
            {
                Log.Write($"{game.Name}: couldn't clear saved data for {origin}: {ex.Message}");
            }
        }

        var state = StateStore.Load();
        var s = state.For(game.Id);
        s.LastOutcome = Outcome.NeedsLogin;
        s.LastDetail = $"You signed out of {game.SiteName} in Settings.";
        s.NotifiedOutcome = Outcome.NeedsLogin; // you did this yourself: no "needs you" notification for it
        StateStore.Save(state);
        Log.Write($"{game.Name}: signed out in Settings ({removed} cookies removed).");
    }

    /// <summary>Signs out of everything, forgets history and settings, and empties the activity log.</summary>
    public static async Task ResetAsync(CoreWebView2 web)
    {
        await web.Profile.ClearBrowsingDataAsync();
        StateStore.Save(new AppState());
        try
        {
            File.Delete(AppPaths.LogFile);
        }
        catch (IOException)
        {
            // The background task may be writing; the log just stays.
        }
        Log.Write("Dailyring was reset: signed out of every game and history cleared.");
    }
}

static class Notifier
{
    static bool _ready;

    /// <summary>A notification was clicked while the app was running (on a pool thread). With no app running, clicking launches it normally.</summary>
    public static event Action? Invoked;

    public static void Init()
    {
        try
        {
            AppNotificationManager.Default.NotificationInvoked += (_, _) => Invoked?.Invoke();
            AppNotificationManager.Default.Register();
            _ready = true;
        }
        catch (Exception ex)
        {
            Log.Write("Notifications unavailable: " + ex.Message);
        }
    }

    public static void Show(string title, string body)
    {
        if (!_ready) return;
        try
        {
            AppNotificationManager.Default.Show(new AppNotificationBuilder().AddText(title).AddText(body).BuildNotification());
        }
        catch (Exception ex)
        {
            Log.Write("Couldn't show notification: " + ex.Message);
        }
    }
}
