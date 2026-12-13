using System.Diagnostics;
using System.Runtime.InteropServices;
using Microsoft.UI.Windowing;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Windows.Graphics;

namespace Dailyring;

public sealed partial class MainWindow : Window
{
    // Window sizes in device-independent pixels (title bar included).
    static readonly (int W, int H) Normal = (960, 660), WithBrowser = (1280, 680), SettingsSize = (960, 680),
        OnboardingSize = (720, 620), OnboardingWide = (1040, 680);

    Microsoft.Web.WebView2.Core.CoreWebView2Environment? _env;
    PageDriver? _page;
    bool _busy;
    bool _syncingToggle;
    Game? _browserGame;
    readonly DispatcherTimer _timer = new() { Interval = TimeSpan.FromSeconds(30) };

    GameCard[] Cards => [GenshinCard, SnapCard];

    public MainWindow()
    {
        InitializeComponent();
        Title = "Dailyring";
        AppWindow.SetIcon(Path.Combine(AppContext.BaseDirectory, "Assets", "AppIcon.ico"));
        StyleTitleBar();

        // Each view has one fixed size, set by the app: no dragging the edges, no maximize.
        if (AppWindow.Presenter is OverlappedPresenter presenter)
        {
            presenter.IsResizable = false;
            presenter.IsMaximizable = false;
        }
        ResizeTo(Normal);

        // Each game's tile and strip colours; no official logos or art (the real icon is read from your installed game).
        GenshinCard.Setup(GameCatalog.Genshin,
            new CardTheme(Ui.Rgb(0xFAEEDA), Ui.Rgb(0x854F0B), "", Ui.Rgb(0xEF9F27), Ui.Rgb(0x854F0B)));
        SnapCard.Setup(GameCatalog.MarvelSnap,
            new CardTheme(Ui.Rgb(0xEEEDFE), Ui.Rgb(0x3C3489), "", Ui.Rgb(0x7F77DD), Ui.Rgb(0x3C3489)));

        foreach (var card in Cards)
            card.ActionRequested += Card_ActionRequested;

        Onboarding.Finished += Onboarding_Finished;

        SettingsPage.BackRequested += (_, _) => ShowMain();
        SettingsPage.ActivityRequested += (_, _) => ShowActivity(backToSettings: true);
        SettingsPage.SignInRequested += (_, game) => { ShowMain(); ShowBrowser(game); };
        SettingsPage.AutoChanged += (_, on) => AutoToggle.IsOn = on; // AutoToggle_Toggled applies it
        SettingsPage.GamesChanged += (_, _) => { ApplyEnabledGames(StateStore.Load()); Refresh(); };
        SettingsPage.ResetRequested += Settings_ResetRequested;
        ActivityPage.BackRequested += (_, _) => { if (_activityBackToSettings) ShowSettings(); else ShowMain(); };
        Onboarding.WantsTallWindow += (_, wide) => ResizeTo(wide ? OnboardingWide : OnboardingSize);

        _timer.Tick += (_, _) => { if (!_busy) Refresh(); };
        _timer.Start();
        Closed += (_, _) => _timer.Stop();
        AppWindow.Changed += AppWindow_Changed;

        SyncToggle();
        ApplyEnabledGames(StateStore.Load());
        Refresh();
        _ = LoadGameIconsAsync();
        _ = InitAsync();
    }

    /// <summary>The standard title bar, in the page's warm grey instead of white.</summary>
    void StyleTitleBar()
    {
        var bar = AppWindow.TitleBar;
        var page = Ui.Rgb(0xFBF5EE);
        bar.BackgroundColor = bar.InactiveBackgroundColor = page;
        bar.ButtonBackgroundColor = bar.ButtonInactiveBackgroundColor = page;
        bar.ButtonHoverBackgroundColor = Ui.Rgb(0xF1E3D5);
        bar.ButtonPressedBackgroundColor = Ui.Rgb(0xE7D5C4);
        bar.ForegroundColor = bar.ButtonForegroundColor = bar.ButtonHoverForegroundColor = Ui.Rgb(0x231A15);
    }

    async Task LoadGameIconsAsync()
    {
        foreach (var card in Cards)
        {
            if (await GameIcons.LoadAsync(card.Game!) is { } icon)
                card.SetIcon(icon);
        }
    }

    async Task InitAsync()
    {
        try
        {
            _env = await Browser.CreateEnvironmentAsync();
            await Web.EnsureCoreWebView2Async(_env);
            _page = new PageDriver(Web.CoreWebView2);
            Web.CoreWebView2.SourceChanged += (_, _) => BrowserUrl.Text = ShortUrl(Web.CoreWebView2.Source);
        }
        catch (Exception ex)
        {
            HeroSub.Text = "Couldn't start the built-in browser: " + ex.Message;
            return;
        }

        var state = StateStore.Load();
        if (!state.Onboarded)
        {
            ShowOnboarding(0);
            return;
        }

        // Opening the app also checks in on anything that's due, quietly.
        var due = Runner.DueGames(DateTimeOffset.UtcNow);
        if (due.Count > 0) await RunGamesAsync(due);
    }

    static string ShortUrl(string url) =>
        Uri.TryCreate(url, UriKind.Absolute, out var u) ? (u.Host + u.AbsolutePath).TrimEnd('/') : url;

    // ---------- Onboarding ----------

    void ShowOnboarding(int step)
    {
        if (_env is null || _busy) return;
        ShowOnly(Onboarding);
        ResizeTo(OnboardingSize);
        Onboarding.Start(_env, StateStore.Load(), AutoToggle.IsOn, step);
    }

    // ---------- Pages: main, settings, activity ----------

    bool _activityBackToSettings;

    /// <summary>Shows one page and hides the others. The browser view belongs to the main page, so it closes.</summary>
    void ShowOnly(UIElement page)
    {
        if (page != MainView) HideBrowser();
        if (page != ActivityPage) ActivityPage.Stop();
        MainView.Visibility = page == MainView ? Visibility.Visible : Visibility.Collapsed;
        SettingsPage.Visibility = page == SettingsPage ? Visibility.Visible : Visibility.Collapsed;
        ActivityPage.Visibility = page == ActivityPage ? Visibility.Visible : Visibility.Collapsed;
        Onboarding.Visibility = page == Onboarding ? Visibility.Visible : Visibility.Collapsed;
    }

    void ShowMain()
    {
        ShowOnly(MainView);
        ResizeTo(Normal);
        Refresh();
    }

    void ShowSettings()
    {
        ShowOnly(SettingsPage);
        ResizeTo(SettingsSize);
        SettingsPage.Load(StateStore.Load(), AutoToggle.IsOn, Web.CoreWebView2);
        SettingsPage.SetBusy(_busy);
    }

    void ShowActivity(bool backToSettings)
    {
        _activityBackToSettings = backToSettings;
        ShowOnly(ActivityPage);
        ResizeTo(Normal);
        ActivityPage.Start(PromptLine());
    }

    /// <summary>The Activity page's last line: what happens next.</summary>
    string PromptLine() =>
        _busy ? "Checking now…"
        : AutoToggle.IsOn ? $"Next background check at {Scheduler.NextSlot(DateTimeOffset.UtcNow).ToLocalTime():HH:mm}"
        : "Automatic check-ins are off";

    void Settings_Click(object sender, RoutedEventArgs e) => ShowSettings();

    void Activity_Click(object sender, RoutedEventArgs e) => ShowActivity(backToSettings: false);

    async void Settings_ResetRequested(object? sender, EventArgs e)
    {
        if (_busy || Web.CoreWebView2 is null) return;
        try
        {
            Web.CoreWebView2.Navigate("about:blank");
            await Accounts.ResetAsync(Web.CoreWebView2);
        }
        catch (Exception ex)
        {
            Log.Write("Reset failed: " + ex.Message);
            return;
        }
        ApplyEnabledGames(StateStore.Load());
        Refresh();
        ShowOnboarding(0);
    }

    async void Onboarding_Finished(object? sender, OnboardingResult result)
    {
        var state = StateStore.Load();
        state.Onboarded = true;
        foreach (var g in GameCatalog.All)
            state.For(g.Id).Enabled = result.Enabled.Contains(g);
        StateStore.Save(state);

        try
        {
            if (result.AutoOn) Scheduler.Enable();
            else Scheduler.Disable();
        }
        catch (Exception ex)
        {
            Log.Write("Couldn't change the schedule: " + ex.Message);
        }
        SyncToggle();

        Onboarding.Stop();
        ApplyEnabledGames(state);
        ShowMain();

        var due = Runner.DueGames(DateTimeOffset.UtcNow);
        if (due.Count > 0) await RunGamesAsync(due);
    }

    /// <summary>Shows only the chosen games' cards and browser tabs.</summary>
    void ApplyEnabledGames(AppState state)
    {
        foreach (var card in Cards)
            card.Visibility = state.For(card.Game!.Id).Enabled ? Visibility.Visible : Visibility.Collapsed;

        BrowserTabs.Children.Clear();
        foreach (var game in state.EnabledGames)
        {
            var tab = new Button
            {
                Content = game.Name,
                Tag = game,
                FontSize = 12,
                Height = 26, // + the group's 3px padding = 32, level with the address box and buttons
                Padding = new Thickness(12, 0, 12, 0),
                BorderThickness = new Thickness(0),
                CornerRadius = new CornerRadius(6),
            };
            tab.Click += (_, _) => ShowBrowser(game);
            BrowserTabs.Children.Add(tab);
        }
        UpdateTabs();
    }

    void UpdateTabs()
    {
        foreach (var tab in BrowserTabs.Children.OfType<Button>())
        {
            bool on = tab.Tag == _browserGame;
            tab.Background = on ? (Microsoft.UI.Xaml.Media.Brush)Application.Current.Resources["DrCard"] : new Microsoft.UI.Xaml.Media.SolidColorBrush(Microsoft.UI.Colors.Transparent);
            tab.FontWeight = on ? Microsoft.UI.Text.FontWeights.SemiBold : Microsoft.UI.Text.FontWeights.Normal;
            tab.Foreground = (Microsoft.UI.Xaml.Media.Brush)Application.Current.Resources[on ? "DrText" : "DrText2"];
        }
    }

    // ---------- Checking ----------

    async Task RunGamesAsync(IEnumerable<Game> games)
    {
        if (_busy || _page is null) return;

        using var runLock = RunLock.TryAcquire();
        if (runLock is null)
        {
            HeroSub.Text = CompactSub.Text = "A background check is running. Try again in a minute.";
            return;
        }

        _busy = true;
        SettingsLink.IsEnabled = false;
        SettingsPage.SetBusy(true);
        ActivityPage.SetPrompt(PromptLine());
        foreach (var c in Cards) c.SetBusy(true);
        UpdateHero(StateStore.Load(), DateTimeOffset.UtcNow);
        try
        {
            foreach (var game in games)
            {
                var card = CardFor(game);
                card.SetChecking("Starting…");
                if (_browserGame is not null) ShowBrowser(game, navigate: false); // the browser follows the run

                Log.Write("Check from the app: " + game.Name);
                await Runner.RunGameAsync(game, _page, step =>
                {
                    card.SetChecking(step);
                    Log.Write($"  {game.Name}: {step}"); // so Activity shows it live, like a background run
                }, notify: false);
                card.SetChecking(null); // done: back to its result
                card.Render(StateStore.Load().For(game.Id), DateTimeOffset.UtcNow, AutoToggle.IsOn);
            }
        }
        finally
        {
            _busy = false;
            SettingsLink.IsEnabled = true;
            SettingsPage.SetBusy(false);
            ActivityPage.SetPrompt(PromptLine());
            foreach (var c in Cards) c.SetBusy(false);
            Refresh();
        }
    }

    void Refresh()
    {
        var now = DateTimeOffset.UtcNow;
        var state = StateStore.Load();
        bool autoOn = AutoToggle.IsOn;

        foreach (var card in Cards)
            card.Render(state.For(card.Game!.Id), now, autoOn);
        UpdateHero(state, now);
    }

    /// <summary>Today, in the navy panel: how many rewards are claimed, what needs you, and what's next.</summary>
    void UpdateHero(AppState state, DateTimeOffset now)
    {
        bool autoOn = AutoToggle.IsOn;
        var enabled = state.EnabledGames.ToList();
        int done = enabled.Count(g =>
        {
            var s = state.For(g.Id);
            return s.LastOutcome is Outcome.CheckedIn or Outcome.AlreadyDone && g.NextDue(s, now) > now;
        });
        var needsYou = enabled.FirstOrDefault(g => state.For(g.Id).LastOutcome is Outcome.NeedsLogin or Outcome.NeedsUser or Outcome.Failed);

        string title = _busy ? "Checking…"
            : enabled.Count == 0 ? "No games turned on"
            : done == enabled.Count ? "All rewards claimed"
            : needsYou is not null ? $"{needsYou.Name} needs you"
            : $"{enabled.Count - done} {(enabled.Count - done == 1 ? "reward" : "rewards")} to claim";
        string next = autoOn ? $"Next background check at {Scheduler.NextSlot(now).ToLocalTime():HH:mm}" : "Automatic check-ins are off";

        DateText.Text = DateTime.Now.ToString("dddd, d MMMM");
        HeroCount.Text = CompactCount.Text = $"{done}/{enabled.Count}";
        HeroTitle.Text = CompactTitle.Text = title;
        HeroSub.Text = next;
        CompactSub.Text = autoOn ? $"{next} · automatic on" : next;
        Ui.DrawRing(HeroRing, 176, r: 72, thickness: 14, gap: 4.2, enabled.Count, done);
        Ui.DrawRing(CompactRing, 72, r: 29, thickness: 7, gap: 3.1, enabled.Count, done);

        LastRunText.Text = state.LastBackgroundRunUtc is { } t
            ? LastRunLine(Ui.ShortWhen(t), state.LastBackgroundSummary)
            : "No background run yet. The hourly run only opens a game's page when a reward is due.";
    }

    /// <summary>"Last run 12:00 · both already claimed" on one line when it fits the panel, else the summary on a line of its own.</summary>
    static string LastRunLine(string when, string? summary)
    {
        if (string.IsNullOrWhiteSpace(summary)) return $"Last run {when}";
        string line = $"Last run {when} · {summary}";
        return line.Length <= 40 ? line : $"Last run {when}\n{char.ToUpperInvariant(summary[0])}{summary[1..]}";
    }

    GameCard CardFor(Game g) => Cards.First(c => c.Game == g);

    async void Card_ActionRequested(object? sender, CardAction action)
    {
        if (sender is not GameCard { Game: { } game }) return;

        if (action == CardAction.Page)
        {
            ShowBrowser(game);
            return;
        }
        await RunGamesAsync([game]);
    }

    // ---------- The browser ----------

    void ShowBrowser(Game game, bool navigate = true)
    {
        _browserGame = game;
        foreach (var c in Cards) c.ShownInBrowser = c.Game == game;
        UpdateTabs();

        if (BrowserPanel.Visibility != Visibility.Visible)
        {
            Hero.Visibility = Visibility.Collapsed;
            HeroCompact.Visibility = Visibility.Visible;
            HeroColumn.Width = new GridLength(0);
            CardsColumn.Width = new GridLength(400);
            BrowserColumn.Width = new GridLength(1, GridUnitType.Star);
            BrowserPanel.Visibility = Visibility.Visible;
            Links.Visibility = Visibility.Collapsed;
            BrowserNote.Visibility = Visibility.Visible;
            foreach (var c in Cards) c.Compact = true;
            ResizeTo(WithBrowser);
        }

        if (navigate && !_busy && Web.CoreWebView2 is not null)
            Web.CoreWebView2.Navigate(game.PageUrl);
    }

    void HideBrowser()
    {
        _browserGame = null;
        foreach (var c in Cards)
        {
            c.ShownInBrowser = false;
            c.Compact = false;
        }
        Hero.Visibility = Visibility.Visible;
        HeroCompact.Visibility = Visibility.Collapsed;
        HeroColumn.Width = new GridLength(300);
        CardsColumn.Width = new GridLength(1, GridUnitType.Star);
        BrowserColumn.Width = new GridLength(0);
        BrowserPanel.Visibility = Visibility.Collapsed;
        Links.Visibility = Visibility.Visible;
        BrowserNote.Visibility = Visibility.Collapsed;
        ResizeTo(Normal);
    }

    void HideBrowser_Click(object sender, RoutedEventArgs e) => HideBrowser();

    void Reload_Click(object sender, RoutedEventArgs e) => Web.CoreWebView2?.Reload();

    // ---------- Automatic check-ins ----------

    void SyncToggle()
    {
        _syncingToggle = true;
        AutoToggle.IsOn = Scheduler.IsEnabled();
        _syncingToggle = false;
    }

    void AutoToggle_Toggled(object sender, RoutedEventArgs e)
    {
        if (_syncingToggle) return;
        try
        {
            if (AutoToggle.IsOn) Scheduler.Enable();
            else Scheduler.Disable();
        }
        catch (Exception ex)
        {
            Log.Write("Couldn't change the schedule: " + ex.Message);
        }
        SyncToggle();
        SettingsPage.SetAuto(AutoToggle.IsOn); // if the schedule couldn't change, Settings shows the truth
        Refresh();
    }

    // ---------- The tray ----------

    /// <summary>Minimized, with "Minimize to the tray" on: off the taskbar, and the tray icon brings it back.</summary>
    void AppWindow_Changed(AppWindow sender, AppWindowChangedEventArgs args)
    {
        if (sender.IsVisible
            && sender.Presenter is OverlappedPresenter { State: OverlappedPresenterState.Minimized }
            && StateStore.Load().MinimizeToTray)
        {
            sender.Hide();
        }
    }

    /// <summary>Shows the window again from the tray or the taskbar, in front.</summary>
    public void BringBack()
    {
        if (!AppWindow.IsVisible) AppWindow.Show();
        if (AppWindow.Presenter is OverlappedPresenter { State: OverlappedPresenterState.Minimized } presenter)
            presenter.Restore();
        Activate();
        SetForegroundWindow(WinRT.Interop.WindowNative.GetWindowHandle(this));
        if (!_busy) Refresh();
    }

    [DllImport("user32.dll")]
    static extern bool SetForegroundWindow(IntPtr hwnd);

    // Sizes are in device-independent pixels, scaled for the screen's DPI. The window is kept on screen:
    // when it grows (the browser view is wider) it moves back left/up if its edge would go past the screen.
    void ResizeTo((int W, int H) size)
    {
        var hwnd = WinRT.Interop.WindowNative.GetWindowHandle(this);
        double scale = GetDpiForWindow(hwnd) / 96.0;
        var work = DisplayArea.GetFromWindowId(AppWindow.Id, DisplayAreaFallback.Nearest).WorkArea;
        int w = Math.Min((int)(size.W * scale), work.Width);
        int h = Math.Min((int)(size.H * scale), work.Height);
        AppWindow.Resize(new SizeInt32(w, h));

        var pos = AppWindow.Position;
        int x = Math.Clamp(pos.X, work.X, work.X + work.Width - w);
        int y = Math.Clamp(pos.Y, work.Y, work.Y + work.Height - h);
        if (x != pos.X || y != pos.Y) AppWindow.Move(new PointInt32(x, y));
    }

    [DllImport("user32.dll")]
    static extern uint GetDpiForWindow(IntPtr hwnd);
}
