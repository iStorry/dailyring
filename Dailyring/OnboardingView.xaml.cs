using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Imaging;
using Microsoft.UI.Xaml.Shapes;
using Microsoft.Web.WebView2.Core;

namespace Dailyring;

public sealed record OnboardingResult(IReadOnlyList<Game> Enabled, bool AutoOn);

/// <summary>
/// First-run setup in four steps: welcome and privacy, pick games, sign in to each game on its
/// own page (detected automatically), and turn on automatic check-ins.
/// </summary>
public sealed partial class OnboardingView : UserControl
{
    public event EventHandler<OnboardingResult>? Finished;

    /// <summary>True when the sign-in step (with its browser) wants a wider window.</summary>
    public event EventHandler<bool>? WantsTallWindow;

    const int StepCount = 4;
    int _step;
    bool _webReady, _checking;
    CoreWebView2Environment? _env;
    PageDriver? _page;
    Game? _current;

    readonly Dictionary<Game, ToggleSwitch> _choices = [];
    readonly Dictionary<Game, Border> _choiceCards = [];
    readonly HashSet<Game> _signedIn = [];
    readonly DispatcherTimer _poll = new() { Interval = TimeSpan.FromSeconds(2.5) };

    static Brush AppBrush(string key) => (Brush)Application.Current.Resources[key];

    public OnboardingView()
    {
        InitializeComponent();
        AppIconImage.Source = new BitmapImage(new Uri(System.IO.Path.Combine(AppContext.BaseDirectory, "Assets", "AppIcon.png")));
        _poll.Tick += async (_, _) => await CheckSignInAsync();
        BuildChoices();
    }

    public void Start(CoreWebView2Environment env, AppState state, bool autoOn, int step = 0)
    {
        _env = env;
        foreach (var (g, sw) in _choices) sw.IsOn = state.For(g.Id).Enabled;
        AutoSwitch.IsOn = autoOn || !state.Onboarded;
        _signedIn.Clear();
        GoTo(step);
    }

    public void Stop()
    {
        _poll.Stop();
        if (_webReady) SignInWeb.CoreWebView2.Navigate("about:blank");
    }

    IEnumerable<Game> Chosen() => GameCatalog.All.Where(g => _choices[g].IsOn);

    // ---------- Navigation ----------

    void GoTo(int step)
    {
        _step = step;
        WelcomeStep.Visibility = Show(step == 0);
        GamesStep.Visibility = Show(step == 1);
        SignInStep.Visibility = Show(step == 2);
        FinishStep.Visibility = Show(step == 3);
        GamesError.Visibility = Visibility.Collapsed;

        BackButton.Visibility = Show(step > 0);
        NextButton.Content = step switch
        {
            0 => "Get started",
            3 => "Start checking in",
            _ => "Continue",
        };

        Dots.Children.Clear();
        for (int i = 0; i < StepCount; i++)
        {
            Dots.Children.Add(new Rectangle
            {
                Width = i == step ? 20 : 8,
                Height = 8,
                RadiusX = 4,
                RadiusY = 4,
                Fill = AppBrush(i == step ? "DrBrandEdge" : "DrCardStroke"),
            });
        }
        AutomationProperties.SetName(Dots, $"Step {step + 1} of {StepCount}");

        _poll.Stop();
        WantsTallWindow?.Invoke(this, step == 2);

        if (step == 2) _ = EnterSignInAsync();
        if (step == 3) FinishSummary.Text = FinishText();
    }

    static Visibility Show(bool on) => on ? Visibility.Visible : Visibility.Collapsed;

    void BackButton_Click(object sender, RoutedEventArgs e)
    {
        if (_step > 0) GoTo(_step - 1);
    }

    void NextButton_Click(object sender, RoutedEventArgs e)
    {
        switch (_step)
        {
            case 1 when !Chosen().Any():
                GamesError.Visibility = Visibility.Visible;
                return;
            case 3:
                _poll.Stop();
                Finished?.Invoke(this, new OnboardingResult(Chosen().ToList(), AutoSwitch.IsOn));
                return;
            default:
                GoTo(_step + 1);
                return;
        }
    }

    // ---------- Step 2: pick games ----------

    void BuildChoices()
    {
        foreach (var game in GameCatalog.All)
        {
            var sw = new ToggleSwitch { IsOn = true, OnContent = "", OffContent = "", MinWidth = 0, VerticalAlignment = VerticalAlignment.Center };
            AutomationProperties.SetName(sw, game.Name);
            _choices[game] = sw;

            var text = new StackPanel { VerticalAlignment = VerticalAlignment.Center, Spacing = 3 };
            text.Children.Add(new TextBlock { Text = game.Name, FontSize = 16, FontWeight = Microsoft.UI.Text.FontWeights.SemiBold, Foreground = AppBrush("DrText") });
            text.Children.Add(new TextBlock
            {
                Text = $"{game.RewardBlurb}\n{game.ResetDescription}.",
                TextWrapping = TextWrapping.Wrap,
                FontSize = 13,
                LineHeight = 19,
                Foreground = AppBrush("DrText2"),
            });

            var grid = new Grid { ColumnSpacing = 16 };
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            grid.Children.Add(GameIcon(game, 56));
            Grid.SetColumn(text, 1);
            grid.Children.Add(text);
            Grid.SetColumn(sw, 2);
            grid.Children.Add(sw);

            var card = new Border { Style = (Style)Application.Current.Resources["DrCardBorder"], Padding = new Thickness(18, 16, 18, 16), Child = grid };
            _choiceCards[game] = card;
            sw.Toggled += (_, _) =>
            {
                GamesError.Visibility = Visibility.Collapsed;
                StyleChoice(game);
            };
            StyleChoice(game);
            GameChoices.Children.Add(card);
        }
    }

    /// <summary>A chosen game's card gets the gold outline.</summary>
    void StyleChoice(Game game)
    {
        bool on = _choices[game].IsOn;
        var card = _choiceCards[game];
        card.BorderThickness = new Thickness(on ? 2 : 1);
        card.BorderBrush = AppBrush(on ? "DrBrandEdge" : "DrCardStroke");
        card.Padding = on ? new Thickness(17, 15, 17, 15) : new Thickness(18, 16, 18, 16);
    }

    /// <summary>The game's real icon, or its coloured placeholder tile if the game isn't installed.</summary>
    static FrameworkElement GameIcon(Game game, double size)
    {
        var (back, fore, glyph) = Ui.Tile(game);
        var image = new Image { Width = size, Height = size, Stretch = Stretch.UniformToFill };
        var tile = new Border
        {
            Width = size,
            Height = size,
            CornerRadius = new CornerRadius(size * 0.22),
            Background = Ui.Brush(back),
            VerticalAlignment = VerticalAlignment.Center,
            Child = new Grid { Children = { new FontIcon { Glyph = glyph, FontSize = size * 0.45, Foreground = Ui.Brush(fore) }, image } },
        };
        _ = SetIconAsync(tile, image, game);
        return tile;
    }

    static async Task SetIconAsync(Border tile, Image image, Game game)
    {
        if (await GameIcons.LoadAsync(game) is { } src)
        {
            image.Source = src;
            tile.Background = null;
            ((Grid)tile.Child).Children.RemoveAt(0); // drop the placeholder symbol
        }
    }

    // ---------- Step 3: sign in ----------

    async Task EnterSignInAsync()
    {
        if (!_webReady)
        {
            if (_env is null) return;
            await SignInWeb.EnsureCoreWebView2Async(_env);
            _page = new PageDriver(SignInWeb.CoreWebView2);
            SignInWeb.CoreWebView2.SourceChanged += (_, _) =>
                SignInUrl.Text = Uri.TryCreate(SignInWeb.CoreWebView2.Source, UriKind.Absolute, out var u) ? u.Host : SignInWeb.CoreWebView2.Source;
            _webReady = true;
        }

        var first = Chosen().FirstOrDefault(g => !_signedIn.Contains(g)) ?? Chosen().First();
        Open(first);
        _poll.Start();
    }

    void Open(Game game)
    {
        _current = game;
        if (_webReady) SignInWeb.CoreWebView2.Navigate(game.PageUrl);
        UpdateRows();
    }

    async Task CheckSignInAsync()
    {
        if (_checking || _current is null || _page is null) return;
        _checking = true;
        try
        {
            if (await _current.IsSignedInAsync(_page) == true && _signedIn.Add(_current))
            {
                Log.Write($"Onboarding: signed in to {_current.Name}.");
                var next = Chosen().FirstOrDefault(g => !_signedIn.Contains(g));
                if (next is not null) Open(next);
                else UpdateRows();
            }
        }
        catch (Exception ex)
        {
            Log.Write("Onboarding sign-in check: " + ex.Message);
        }
        finally
        {
            _checking = false;
        }
    }

    /// <summary>One row per chosen game: signed in (green check), showing on the right (gold), or not yet.</summary>
    void UpdateRows()
    {
        SignInRows.Children.Clear();
        foreach (var game in Chosen())
        {
            bool signedIn = _signedIn.Contains(game);
            bool current = game == _current && !signedIn;

            var name = new TextBlock { Text = game.Name, FontSize = 15, FontWeight = Microsoft.UI.Text.FontWeights.SemiBold, Foreground = AppBrush("DrText") };
            var status = new TextBlock
            {
                FontSize = 12,
                TextWrapping = TextWrapping.Wrap,
                Text = signedIn ? "Signed in. Saved only on this PC." : current ? "Showing on the right" : "Not signed in yet",
                Foreground = AppBrush(signedIn ? "DrSuccess" : current ? "DrLink" : "DrText2"),
                FontWeight = current ? Microsoft.UI.Text.FontWeights.SemiBold : Microsoft.UI.Text.FontWeights.Normal,
            };
            var text = new StackPanel { VerticalAlignment = VerticalAlignment.Center, Spacing = 2, Children = { name, status } };

            var row = new Grid { ColumnSpacing = 12 };
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            row.Children.Add(GameIcon(game, 40));
            Grid.SetColumn(text, 1);
            row.Children.Add(text);

            if (signedIn)
            {
                var check = new Border
                {
                    Width = 22,
                    Height = 22,
                    CornerRadius = new CornerRadius(11),
                    Background = AppBrush("DrSuccessBack"),
                    VerticalAlignment = VerticalAlignment.Center,
                    Child = new FontIcon { Glyph = "", FontSize = 11, Foreground = AppBrush("DrSuccess") },
                };
                AutomationProperties.SetName(check, "Signed in");
                Grid.SetColumn(check, 2);
                row.Children.Add(check);
            }
            else if (!current)
            {
                var button = new Button { Content = "Sign in", MinHeight = 32, VerticalAlignment = VerticalAlignment.Center };
                button.Click += (_, _) => Open(game);
                Grid.SetColumn(button, 2);
                row.Children.Add(button);
            }

            var content = new StackPanel { Spacing = 10, Children = { row } };
            if (current)
            {
                content.Children.Add(new TextBlock
                {
                    Text = game.SignInHint,
                    FontSize = 13,
                    LineHeight = 19,
                    TextWrapping = TextWrapping.Wrap,
                    Foreground = Ui.Brush(0x3B3833),
                });
            }

            SignInRows.Children.Add(new Border
            {
                Style = (Style)Application.Current.Resources["DrCardBorder"],
                BorderThickness = new Thickness(current ? 2 : 1),
                BorderBrush = AppBrush(current ? "DrBrandEdge" : "DrCardStroke"),
                Padding = current ? new Thickness(15, 13, 15, 13) : new Thickness(16, 14, 16, 14),
                Child = content,
            });
        }

        bool all = Chosen().All(_signedIn.Contains);
        SignInNote.Text = all ? "All signed in. Continue when you're ready." : "You can also skip this and sign in later from each game's card.";
        bool currentDone = _current is not null && _signedIn.Contains(_current);
        SignInSpinner.IsActive = !currentDone;
        SignInSpinner.Visibility = Show(!currentDone);
        SignInStatus.Text = currentDone ? "Signed in" : "Waiting for you to sign in";
    }

    // ---------- Step 4: finish ----------

    string FinishText()
    {
        var ready = Chosen().Where(_signedIn.Contains).Select(g => g.Name).ToList();
        var pending = Chosen().Where(g => !_signedIn.Contains(g)).Select(g => g.Name).ToList();

        string text = ready.Count switch
        {
            0 => "",
            1 => $"{ready[0]} is ready. ",
            _ => $"{string.Join(" and ", ready)} are ready. ",
        };
        if (pending.Count > 0)
        {
            text += $"{string.Join(" and ", pending)} still {(pending.Count == 1 ? "needs" : "need")} you to sign in. " +
                    "You can do that any time from its card.";
        }
        else
        {
            text += "Dailyring will claim today's rewards as soon as you finish.";
        }
        return text.Trim();
    }
}
