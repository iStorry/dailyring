using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Windows.UI;

namespace Dailyring;

/// <summary>A game's look: its icon tile and the colours of its 7-day strip.</summary>
public sealed record CardTheme(Color IconBack, Color IconFore, string Glyph, Color StripOn, Color StripToday);

/// <summary>What a card's button asks the window to do.</summary>
public enum CardAction { None, Check, Page }

public sealed partial class GameCard : UserControl
{
    public Game? Game { get; private set; }

    /// <summary>The card asks for a check now, or for its game's page in the browser.</summary>
    public event EventHandler<CardAction>? ActionRequested;

    CardTheme? _theme;
    (GameState State, DateTimeOffset Now, bool AutoOn)? _last;
    string? _checkingStep;
    bool _busy, _compact, _shown;
    CardAction _primary, _secondary;

    public GameCard()
    {
        InitializeComponent();
    }

    public void Setup(Game game, CardTheme theme)
    {
        Game = game;
        _theme = theme;
        TitleText.Text = game.Name;
        IconBox.Background = new SolidColorBrush(theme.IconBack);
        GameIcon.Glyph = theme.Glyph;
        GameIcon.Foreground = new SolidColorBrush(theme.IconFore);
    }

    /// <summary>Swaps the placeholder symbol for the game's real icon.</summary>
    public void SetIcon(ImageSource icon)
    {
        GameImage.Source = icon;
        GameImage.Visibility = Visibility.Visible;
        GameIcon.Visibility = Visibility.Collapsed;
        IconBox.Background = null;
    }

    /// <summary>The narrow card used beside the browser.</summary>
    public bool Compact
    {
        get => _compact;
        set { _compact = value; Redraw(); }
    }

    /// <summary>This game's page is the one in the browser.</summary>
    public bool ShownInBrowser
    {
        get => _shown;
        set { _shown = value; Redraw(); }
    }

    /// <summary>While another game is being checked: no "Check now" here.</summary>
    public void SetBusy(bool busy)
    {
        _busy = busy;
        if (!busy) _checkingStep = null;
        Redraw();
    }

    /// <summary>This game is being checked right now; <paramref name="step"/> says what's happening (null: done).</summary>
    public void SetChecking(string? step)
    {
        _checkingStep = step;
        Redraw();
    }

    public void Render(GameState s, DateTimeOffset now, bool autoOn)
    {
        _last = (s, now, autoOn);
        Redraw();
    }

    enum Kind { Claimed, Waiting, NotChecked, SignIn, NeedsYou, Failed, Checking }

    void Redraw()
    {
        if (Game is null || _theme is null || _last is not { } last) return;
        var (s, now, autoOn) = last;

        var due = Game.NextDue(s, now);
        Kind kind = _checkingStep is not null ? Kind.Checking : s.LastOutcome switch
        {
            null => Kind.NotChecked,
            Outcome.CheckedIn or Outcome.AlreadyDone => due > now ? Kind.Claimed : Kind.Waiting,
            Outcome.NeedsLogin => Kind.SignIn,
            Outcome.NeedsUser => Kind.NeedsYou,
            _ => Kind.Failed,
        };

        DateTimeOffset? next = kind == Kind.Claimed
            ? (autoOn ? Scheduler.NextSlot(due) : due)
            : autoOn ? Scheduler.NextSlot(now) : null;

        string title = "", text = "", footer = "";
        bool accent = false;
        (string Label, CardAction Action) primary = ("Check now", CardAction.Check);
        (string Label, CardAction Action)? secondary = ("Open page", CardAction.Page);

        switch (kind)
        {
            case Kind.Claimed:
                SetPill("Claimed", "", 0x0F6B3A, 0xE3F4E8);
                footer = autoOn ? $"{Game.ResetDescription} · next check {Ui.When(next!.Value)}" : $"{Game.ResetDescription} · automatic check-ins off";
                break;
            case Kind.Waiting or Kind.NotChecked:
                SetPill(kind == Kind.Waiting ? "Not claimed yet" : "Not checked yet", "", 0x5F5B53, 0xEFECE6);
                title = kind == Kind.Waiting ? "Today's reward is waiting" : "Ready for its first check";
                text = next is { } n ? $"Dailyring claims it at {n.ToLocalTime():HH:mm}, or check now." : "Automatic check-ins are off. Check now to claim it.";
                footer = Game.ResetDescription;
                break;
            case Kind.SignIn:
                SetPill("Sign in needed", "", 0x7A4A00, 0xFDF0D5);
                title = $"You're signed out of {Game.SiteName}";
                text = "Sign in once on its own page. Dailyring never sees your password, and takes it from there.";
                footer = "Today's reward is waiting";
                primary = ("Sign in", CardAction.Page);
                secondary = null;
                accent = true;
                break;
            case Kind.NeedsYou:
                SetPill("Needs you", "", 0x7A4A00, 0xFDF0D5);
                title = Capitalize($"{Game.SiteName} wants a quick step");
                text = s.LastDetail ?? "";
                footer = s.LastRunUtc is { } r ? $"Checked {Ui.When(r)}" : "";
                primary = ("Open page to finish", CardAction.Page);
                secondary = null;
                accent = true;
                break;
            case Kind.Failed:
                SetPill("Couldn't check", "", 0x9B1C1C, 0xFBE6E6);
                title = "Couldn't check just now";
                text = (s.LastDetail ?? "").Trim()
                     + (s.FailStreak > 1 ? $" Tried {s.FailStreak} times." : "")
                     + (autoOn ? " Dailyring keeps trying every hour, so you don't have to." : "");
                footer = next is { } t ? $"Next try {t.ToLocalTime():HH:mm}" : "";
                primary = ("Try now", CardAction.Check);
                break;
            case Kind.Checking:
                SetPill("Checking", "", 0x233A6B, 0xE6ECF8);
                title = _checkingStep!;
                text = "Usually takes a few seconds.";
                primary = ("Watch in browser", CardAction.Page);
                secondary = null;
                break;
        }

        // Body
        Root.Padding = _compact ? new Thickness(16, 14, 16, 14) : new Thickness(20, 18, 20, 18);
        Body.Spacing = _compact ? 10 : 14;
        IconBox.Width = IconBox.Height = _compact ? 36 : 44;
        IconBox.CornerRadius = new CornerRadius(_compact ? 9 : 10);
        TitleText.FontSize = _compact ? 15 : 16;

        ClaimedBody.Visibility = Show(!_compact && kind == Kind.Claimed);
        MessageBody.Visibility = Show(!_compact && kind != Kind.Claimed);
        Progress.Visibility = Show(kind == Kind.Checking);
        MessageTitle.Text = title;
        MessageText.Text = text;
        MessageText.Visibility = Show(text.Length > 0);

        if (kind == Kind.Claimed)
        {
            RewardText.Text = s.Reward ?? "Claimed";
            StripLabel.Text = s.Extra is { } x && x.StartsWith("day ", StringComparison.OrdinalIgnoreCase)
                ? $"Day {x[4..]} this month"
                : "Last 7 days";
            DrawStrip(s);
        }

        SubtitleText.Text = !_compact ? Game.Subtitle
            : kind == Kind.Claimed ? string.Join(" · ", new[] { s.Reward, s.Extra ?? (next is { } n2 ? $"next {Ui.When(n2)}" : null) }.Where(v => !string.IsNullOrEmpty(v)))
            : title;

        // Beside the browser: the shown game says so, the others offer to show theirs.
        if (_compact)
        {
            if (_shown)
            {
                footer = "Showing in the browser";
                if (primary.Action == CardAction.Page) primary = ("Check now", CardAction.Check);
            }
            else if (kind == Kind.Claimed)
            {
                footer = Game.ResetDescription;
                primary = ("Open page", CardAction.Page);
            }
            secondary = null;
        }

        FooterText.Text = footer;
        FooterText.Foreground = (Brush)Application.Current.Resources[_compact && _shown ? "DrLink" : "DrText2"];
        FooterText.FontWeight = _compact && _shown ? Microsoft.UI.Text.FontWeights.SemiBold : Microsoft.UI.Text.FontWeights.Normal;

        _primary = primary.Action;
        PrimaryButton.Content = primary.Label;
        PrimaryButton.Style = accent && !_compact ? (Style)Application.Current.Resources["AccentButtonStyle"] : null;
        PrimaryButton.IsEnabled = !(_busy && _primary == CardAction.Check);

        _secondary = secondary?.Action ?? CardAction.None;
        SecondaryButton.Visibility = Show(secondary is not null);
        SecondaryButton.Content = secondary?.Label;
        SecondaryButton.IsEnabled = !(_busy && _secondary == CardAction.Check);

        Root.BorderThickness = new Thickness(_shown && _compact ? 2 : 1);
        Root.BorderBrush = (Brush)Application.Current.Resources[_shown && _compact ? "DrBrandEdge" : "DrCardStroke"];
    }

    void SetPill(string text, string glyph, uint fore, uint back)
    {
        PillText.Text = text;
        PillIcon.Glyph = glyph;
        PillText.Foreground = PillIcon.Foreground = Ui.Brush(fore);
        Pill.Background = Ui.Brush(back);
    }

    /// <summary>The last 7 days, today last and outlined: filled where the reward was claimed.</summary>
    void DrawStrip(GameState s)
    {
        Strip.Children.Clear();
        var today = DateOnly.FromDateTime(DateTime.Today);
        for (int i = 6; i >= 0; i--)
        {
            var day = today.AddDays(-i);
            bool claimed = s.ClaimedDays.Contains(day);
            var square = new Border
            {
                Width = 14,
                Height = 14,
                CornerRadius = new CornerRadius(4),
                Background = claimed ? new SolidColorBrush(_theme!.StripOn) : Ui.Brush(0xECE9E2),
            };
            if (i > 0)
            {
                Strip.Children.Add(square);
                continue;
            }

            // Today: a 2px ring 1px outside the square, drawn over the gap so the squares stay evenly spaced.
            Strip.Children.Add(new Border
            {
                Width = 20,
                Height = 20,
                Margin = new Thickness(-3),
                Padding = new Thickness(1),
                CornerRadius = new CornerRadius(7),
                BorderThickness = new Thickness(2),
                BorderBrush = new SolidColorBrush(claimed ? _theme!.StripToday : Ui.Rgb(0xC9B8A8)),
                Child = square,
            });
        }
        ToolTipService.SetToolTip(Strip, $"Claimed on {Enumerable.Range(0, 7).Count(i => s.ClaimedDays.Contains(today.AddDays(-i)))} of the last 7 days");
    }

    static Visibility Show(bool on) => on ? Visibility.Visible : Visibility.Collapsed;

    static string Capitalize(string s) => s.Length == 0 ? s : char.ToUpperInvariant(s[0]) + s[1..];

    void PrimaryButton_Click(object sender, RoutedEventArgs e) => ActionRequested?.Invoke(this, _primary);

    void SecondaryButton_Click(object sender, RoutedEventArgs e) => ActionRequested?.Invoke(this, _secondary);
}
