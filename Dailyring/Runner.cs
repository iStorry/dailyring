using Microsoft.UI.Xaml;
using Microsoft.Web.WebView2.Core;
using Windows.Foundation;

namespace Dailyring;

static class Runner
{
    public static List<Game> DueGames(DateTimeOffset now)
    {
        var state = StateStore.Load();
        if (!state.Onboarded) return [];
        return state.EnabledGames.Where(g => g.NextDue(state.For(g.Id), now) <= now).ToList();
    }

    /// <summary>
    /// Runs one game and records the result. With <paramref name="notify"/>, tells you (once) when it needs you.
    /// With <paramref name="retryAfter"/>, a failure gets one more try after that wait, and the two count as one failed run.
    /// </summary>
    public static async Task<CheckInResult> RunGameAsync(Game game, PageDriver page, Action<string> progress, bool notify,
        TimeSpan? retryAfter = null)
    {
        var r = await TryRunAsync(game, page, progress);
        if (r.Outcome == Outcome.Failed && retryAfter is { } wait)
        {
            Log.Write($"{game.Name}: failed, trying once more. {r.Detail}");
            await Task.Delay(wait);
            r = await TryRunAsync(game, page, progress);
        }

        var state = StateStore.Load();
        var s = state.For(game.Id);
        s.LastRunUtc = DateTimeOffset.UtcNow;
        s.LastOutcome = r.Outcome;
        s.LastDetail = r.Detail;
        if (r.Reward is not null) s.Reward = r.Reward;
        if (r.Extra is not null) s.Extra = r.Extra;

        if (r.IsSuccess)
        {
            s.LastSuccessUtc = s.LastRunUtc;
            s.MarkClaimed(s.LastSuccessUtc.Value);
            s.FailStreak = 0;
            s.NotifiedOutcome = null;
        }
        else if (r.Outcome == Outcome.Failed)
        {
            s.FailStreak++;
        }

        if (notify)
        {
            if (r.Outcome is Outcome.NeedsLogin or Outcome.NeedsUser && s.NotifiedOutcome != r.Outcome)
            {
                Notifier.Show($"{game.Name} check-in needs you",
                    r.Outcome == Outcome.NeedsLogin ? "You're signed out. Open Dailyring and sign in again." : r.Detail);
                s.NotifiedOutcome = r.Outcome;
            }
            else if (r.Outcome == Outcome.Failed && s.FailStreak == 3)
            {
                Notifier.Show($"{game.Name} check-in keeps failing", r.Detail);
            }
        }

        StateStore.Save(state);
        Log.Write($"{game.Name}: {r.Outcome}. {r.Detail}");
        return r;
    }

    static async Task<CheckInResult> TryRunAsync(Game game, PageDriver page, Action<string> progress)
    {
        try
        {
            return await game.RunAsync(page, progress);
        }
        catch (Exception ex)
        {
            return new(Outcome.Failed, ex.Message);
        }
    }

    public static string Summarize(Game game, CheckInResult r) => r.Outcome switch
    {
        Outcome.CheckedIn => $"{game.Name} claimed",
        Outcome.AlreadyDone => $"{game.Name} already claimed",
        Outcome.NeedsLogin => $"{game.Name} needs sign-in",
        Outcome.NeedsUser => $"{game.Name} needs you",
        _ => $"{game.Name} failed",
    };
}

/// <summary>
/// The "--auto" mode used by the hourly task: if any game is due, check in with the same browser and
/// sign-ins as the window, attached to a window that is never shown. Nothing due means it exits at once.
/// </summary>
static class HeadlessHost
{
    public static async Task RunAsync()
    {
        using var runLock = RunLock.TryAcquire();
        if (runLock is null) return; // the window (or another run) is checking right now

        var due = Runner.DueGames(DateTimeOffset.UtcNow);
        if (due.Count == 0) return;
        bool notify = StateStore.Load().NotifyWhenNeeded;

        Log.Write("Background run: " + string.Join(", ", due.Select(g => g.Name)));

        var host = new Window(); // never activated, so never visible
        CoreWebView2Controller? controller = null;
        var summary = new List<string>();

        try
        {
            var hwnd = WinRT.Interop.WindowNative.GetWindowHandle(host);
            var env = await Browser.CreateEnvironmentAsync();
            controller = await env.CreateCoreWebView2ControllerAsync(
                CoreWebView2ControllerWindowReference.CreateFromWindowHandle((ulong)hwnd));
            controller.Bounds = new Rect(0, 0, 1280, 900);
            controller.IsVisible = true;

            var web = controller.CoreWebView2;
            web.IsMuted = true;
            web.NewWindowRequested += (_, e) => e.Handled = true; // no pop-ups in the background
            var page = new PageDriver(web);

            foreach (var game in due)
            {
                // One quick retry on failure: right after the PC wakes, the network often isn't up yet.
                var r = await Runner.RunGameAsync(game, page, step => Log.Write($"  {game.Name}: {step}"),
                    notify, retryAfter: TimeSpan.FromSeconds(30));
                summary.Add(Runner.Summarize(game, r));
            }
        }
        catch (Exception ex)
        {
            Log.Write("Background run failed: " + ex.Message);
            summary.Add("failed to start the browser");
        }
        finally
        {
            controller?.Close();
            host.Close();
        }

        var state = StateStore.Load();
        state.LastBackgroundRunUtc = DateTimeOffset.UtcNow;
        state.LastBackgroundSummary = string.Join(", ", summary);
        StateStore.Save(state);
    }
}
