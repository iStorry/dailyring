using System.Diagnostics;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Microsoft.Web.WebView2.Core;

namespace Dailyring;

/// <summary>
/// Settings: which games are checked, signing in and out of each, automatic check-ins, notifications, startup and the tray,
/// the activity log and data folder, and resetting the app (the only way setup runs again).
/// </summary>
public sealed partial class SettingsView : UserControl
{
    public event EventHandler? BackRequested;
    public event EventHandler? ActivityRequested;
    public event EventHandler? ResetRequested;

    /// <summary>A game's page should open in the browser view to sign in.</summary>
    public event EventHandler<Game>? SignInRequested;

    /// <summary>Automatic check-ins switched; the window owns the schedule.</summary>
    public event EventHandler<bool>? AutoChanged;

    /// <summary>A game was turned on or off, or signed out: the main window should redraw.</summary>
    public event EventHandler? GamesChanged;

    CoreWebView2? _web;
    bool _loading, _busy;
    readonly Dictionary<Game, (ToggleSwitch Switch, StackPanel Footer)> _cards = [];

    static Brush AppBrush(string key) => (Brush)Application.Current.Resources[key];

    public SettingsView()
    {
        InitializeComponent();
        var version = typeof(SettingsView).Assembly.GetName().Version;
        VersionText.Text = version is null ? "Dailyring" : $"Dailyring {version.Major}.{version.Minor}";
        foreach (var game in GameCatalog.All) GameCards.Children.Add(BuildCard(game));
    }

    /// <summary>Fills the page from the saved settings. <paramref name="web"/> is the app's browser, for sign-in status and sign-out.</summary>
    public void Load(AppState state, bool autoOn, CoreWebView2? web)
    {
        _web = web;
        _loading = true;
        AutoSwitch.IsOn = autoOn;
        NotifySwitch.IsOn = state.NotifyWhenNeeded;
        StartupSwitch.IsOn = StartupEntry.IsEnabled();
        TraySwitch.IsOn = state.MinimizeToTray;
        foreach (var (game, card) in _cards) card.Switch.IsOn = state.For(game.Id).Enabled;
        _loading = false;
        _ = RefreshSignInsAsync();
    }

    /// <summary>While a check runs, signing out and resetting wait.</summary>
    public void SetBusy(bool busy)
    {
        _busy = busy;
        ResetButton.IsEnabled = !busy;
        _ = RefreshSignInsAsync();
    }

    public void SetAuto(bool on)
    {
        _loading = true;
        AutoSwitch.IsOn = on;
        _loading = false;
    }

    // ---------- Games ----------

    Border BuildCard(Game game)
    {
        var (back, fore, glyph) = Ui.Tile(game);
        var icon = new Image { Width = 44, Height = 44, Stretch = Stretch.UniformToFill };
        var tile = new Border
        {
            Width = 44,
            Height = 44,
            CornerRadius = new CornerRadius(10),
            Background = Ui.Brush(back),
            Child = new Grid { Children = { new FontIcon { Glyph = glyph, FontSize = 20, Foreground = Ui.Brush(fore) }, icon } },
        };
        _ = LoadIconAsync(game, tile, icon);

        var name = new TextBlock { Text = game.Name, FontSize = 16, FontWeight = Microsoft.UI.Text.FontWeights.SemiBold, Foreground = AppBrush("DrText") };
        var line = new TextBlock { Text = game.SettingsLine, Style = (Style)Application.Current.Resources["DrCaption"], Margin = new Thickness(0, 2, 0, 0) };
        var text = new StackPanel { VerticalAlignment = VerticalAlignment.Center, Children = { name, line } };

        var sw = new ToggleSwitch { VerticalAlignment = VerticalAlignment.Center };
        AutomationProperties.SetName(sw, $"Check in to {game.Name}");
        sw.Toggled += (_, _) => GameSwitch_Toggled(game, sw.IsOn);

        var header = new Grid { ColumnSpacing = 12 };
        header.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        header.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        header.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        header.Children.Add(tile);
        Grid.SetColumn(text, 1);
        header.Children.Add(text);
        Grid.SetColumn(sw, 2);
        header.Children.Add(sw);

        // Footer: filled in by RefreshSignInsAsync once the sign-in status is known.
        var footer = new StackPanel();
        var footerBorder = new Border
        {
            BorderBrush = AppBrush("DrDivider"),
            BorderThickness = new Thickness(0, 1, 0, 0),
            Padding = new Thickness(0, 12, 0, 0),
            Child = footer,
            MinHeight = 45,
        };
        _cards[game] = (sw, footer);

        return new Border
        {
            Style = (Style)Application.Current.Resources["DrCardBorder"],
            Padding = new Thickness(18, 16, 18, 16),
            Child = new StackPanel { Spacing = 12, Children = { header, footerBorder } },
        };
    }

    static async Task LoadIconAsync(Game game, Border tile, Image image)
    {
        if (await GameIcons.LoadAsync(game) is { } src)
        {
            image.Source = src;
            tile.Background = null;
            ((Grid)tile.Child).Children.RemoveAt(0);
        }
    }

    void GameSwitch_Toggled(Game game, bool on)
    {
        if (_loading) return;
        var state = StateStore.Load();
        state.For(game.Id).Enabled = on;
        StateStore.Save(state);
        Log.Write($"{game.Name}: turned {(on ? "on" : "off")} in Settings.");
        GamesChanged?.Invoke(this, EventArgs.Empty);
    }

    enum SignIn { In, Out, Unknown }

    /// <summary>
    /// Signed in or out, from the cookie names where the game can tell that way, else from the last check.
    /// A check that found you signed out wins over a cookie that's still there (it may have expired).
    /// </summary>
    async Task<SignIn> StatusAsync(Game game, GameState s)
    {
        if (s.LastOutcome == Outcome.NeedsLogin) return SignIn.Out;
        if (_web is not null && await game.HasSavedSignInAsync(_web.CookieManager) is { } saved)
            return saved ? SignIn.In : SignIn.Out;
        return s.LastSuccessUtc is not null ? SignIn.In : SignIn.Unknown;
    }

    async Task RefreshSignInsAsync()
    {
        var state = StateStore.Load();
        foreach (var (game, card) in _cards)
        {
            var status = await StatusAsync(game, state.For(game.Id));
            FillFooter(game, card.Footer, status);
        }
    }

    void FillFooter(Game game, StackPanel footer, SignIn status)
    {
        var (dot, word, color, rest) = status switch
        {
            SignIn.In => (0x0F6B3Au, "Signed in", 0x0F6B3Au, game.AccountName),
            SignIn.Out => (0xE0A93Au, "Signed out", 0x7A4A00u, "sign in to keep claiming"),
            _ => (0xB9B3A6u, "Not checked yet", 0x5F5B53u, "sign in on its page"),
        };

        var row = new Grid { ColumnSpacing = 8 };
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

        row.Children.Add(new Border { Width = 8, Height = 8, CornerRadius = new CornerRadius(4), Background = Ui.Brush(dot), VerticalAlignment = VerticalAlignment.Center });

        var label = new TextBlock { VerticalAlignment = VerticalAlignment.Center, TextTrimming = TextTrimming.CharacterEllipsis, FontSize = 12, Foreground = AppBrush("DrText2") };
        label.Inlines.Add(new Microsoft.UI.Xaml.Documents.Run { Text = word, FontSize = 13, FontWeight = Microsoft.UI.Text.FontWeights.SemiBold, Foreground = Ui.Brush(color) });
        label.Inlines.Add(new Microsoft.UI.Xaml.Documents.Run { Text = " · " + rest });
        Grid.SetColumn(label, 1);
        row.Children.Add(label);

        Button Action(string text, RoutedEventHandler click, bool accent = false)
        {
            var b = new Button { Content = text, FontSize = 13, MinHeight = 32, Padding = new Thickness(accent ? 14 : 12, 0, accent ? 14 : 12, 0), VerticalAlignment = VerticalAlignment.Center };
            if (accent)
            {
                b.Style = (Style)Application.Current.Resources["AccentButtonStyle"];
                b.FontWeight = Microsoft.UI.Text.FontWeights.SemiBold;
            }
            AutomationProperties.SetName(b, $"{text}, {game.Name}");
            b.Click += click;
            return b;
        }

        if (status == SignIn.In)
        {
            var open = Action("Open page", (_, _) => SignInRequested?.Invoke(this, game));
            var signOut = Action("Sign out", async (s, _) => await SignOutAsync(game, (Button)s));
            signOut.IsEnabled = !_busy && _web is not null;
            Grid.SetColumn(open, 2);
            Grid.SetColumn(signOut, 3);
            row.Children.Add(open);
            row.Children.Add(signOut);
        }
        else
        {
            var signIn = Action("Sign in", (_, _) => SignInRequested?.Invoke(this, game), accent: true);
            Grid.SetColumn(signIn, 3);
            row.Children.Add(signIn);
        }

        footer.Children.Clear();
        footer.Children.Add(row);
    }

    async Task SignOutAsync(Game game, Button button)
    {
        if (_web is null || _busy) return;
        button.IsEnabled = false;
        try
        {
            await Accounts.SignOutAsync(_web, game);
        }
        catch (Exception ex)
        {
            Log.Write($"{game.Name}: sign-out failed: {ex.Message}");
        }
        await RefreshSignInsAsync();
        GamesChanged?.Invoke(this, EventArgs.Empty);
    }

    // ---------- Check-ins ----------

    void AutoSwitch_Toggled(object sender, RoutedEventArgs e)
    {
        if (!_loading) AutoChanged?.Invoke(this, AutoSwitch.IsOn);
    }

    void NotifySwitch_Toggled(object sender, RoutedEventArgs e)
    {
        if (_loading) return;
        var state = StateStore.Load();
        state.NotifyWhenNeeded = NotifySwitch.IsOn;
        StateStore.Save(state);
    }

    // ---------- Startup and tray ----------

    void StartupSwitch_Toggled(object sender, RoutedEventArgs e)
    {
        if (_loading) return;
        try
        {
            StartupEntry.Set(StartupSwitch.IsOn);
            Log.Write($"Start with Windows turned {(StartupSwitch.IsOn ? "on" : "off")}.");
        }
        catch (Exception ex)
        {
            Log.Write("Couldn't change Start with Windows: " + ex.Message);
        }
        // Show what Windows actually has, if the change didn't take.
        _loading = true;
        StartupSwitch.IsOn = StartupEntry.IsEnabled();
        _loading = false;
    }

    void TraySwitch_Toggled(object sender, RoutedEventArgs e)
    {
        if (_loading) return;
        var state = StateStore.Load();
        state.MinimizeToTray = TraySwitch.IsOn;
        StateStore.Save(state);
    }

    // ---------- Privacy and data ----------

    void Activity_Click(object sender, RoutedEventArgs e) => ActivityRequested?.Invoke(this, EventArgs.Empty);

    void DataFolder_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            Process.Start(new ProcessStartInfo("explorer.exe", $"\"{AppPaths.Root}\"") { UseShellExecute = true });
        }
        catch (Exception ex)
        {
            Log.Write("Couldn't open the data folder: " + ex.Message);
        }
    }

    async void Reset_Click(object sender, RoutedEventArgs e)
    {
        var dialog = new ContentDialog
        {
            XamlRoot = XamlRoot,
            Title = "Reset Dailyring?",
            Content = "This signs you out of every game, deletes your check-in history and activity, and starts setup again. Your game accounts aren't affected.",
            PrimaryButtonText = "Reset",
            CloseButtonText = "Cancel",
            DefaultButton = ContentDialogButton.Close,
        };
        if (await dialog.ShowAsync() == ContentDialogResult.Primary)
            ResetRequested?.Invoke(this, EventArgs.Empty);
    }

    void Back_Click(object sender, RoutedEventArgs e) => BackRequested?.Invoke(this, EventArgs.Empty);
}
