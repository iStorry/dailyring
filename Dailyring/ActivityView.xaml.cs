using System.Globalization;
using System.Text.RegularExpressions;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Documents;
using Microsoft.UI.Xaml.Media;
using Windows.ApplicationModel.DataTransfer;

namespace Dailyring;

/// <summary>
/// The activity log inside the app, styled like a terminal: each line coloured by what it is (a result,
/// a step of a check, a background run, setup), filterable by game, and updated live while a check runs.
/// </summary>
public sealed partial class ActivityView : UserControl
{
    public event EventHandler? BackRequested;

    const int MaxLines = 800; // the newest; older lines stay in the file
    static readonly FontFamily Mono = new("Cascadia Mono, Consolas");
    static readonly Regex LinePattern = new(@"^(\d{4}-\d{2}-\d{2}) (\d{2}:\d{2}:\d{2})  (.*)$");
    static readonly Regex ResultPattern = new(@"^(CheckedIn|AlreadyDone|NeedsLogin|NeedsUser|Failed)\.\s?(.*)$");

    // Colours on the terminal's dark ground (all at least 4.5:1 against #141A2E).
    const uint TimeColor = 0x8A90A6, TextColor = 0xE6E2DA, StepColor = 0xA9A391, NeutralSource = 0xC9C3B4,
        Claimed = 0x6FD08C, AlreadyClaimed = 0x8FCB9F, NeedsYou = 0xF5B83D, FailedColor = 0xF07A7A;

    static uint GameColor(Game g) => g == GameCatalog.Genshin ? 0xF2B45Au : 0xB3ADF5u;

    Game? _filter;
    long _lastLength = -1;
    DateTime _lastWrite;
    List<Entry> _shown = [];
    readonly DispatcherTimer _watch = new() { Interval = TimeSpan.FromSeconds(1) };
    readonly DispatcherTimer _blink = new() { Interval = TimeSpan.FromMilliseconds(530) };

    sealed record Entry(DateOnly Day, string Time, string Source, uint SourceColor, List<(string Text, uint Color)> Message,
        Game[] Games, string Raw);

    public ActivityView()
    {
        InitializeComponent();
        BuildFilters();
        _watch.Tick += (_, _) => ReloadIfChanged();
        _blink.Tick += (_, _) => Caret.Opacity = Caret.Opacity > 0 ? 0 : 0.8;
    }

    /// <summary>Shows the log from the start; keeps it live until <see cref="Stop"/>.</summary>
    public void Start(string prompt)
    {
        SetPrompt(prompt);
        _lastLength = -1;
        ReloadIfChanged(forceBottom: true);
        _watch.Start();
        if (new Windows.UI.ViewManagement.UISettings().AnimationsEnabled) _blink.Start();
    }

    public void Stop()
    {
        _watch.Stop();
        _blink.Stop();
        Caret.Opacity = 0.8;
    }

    /// <summary>The last line, like a prompt: what happens next.</summary>
    public void SetPrompt(string text) => PromptText.Text = text;

    // ---------- Filter ----------

    void BuildFilters()
    {
        foreach (var game in new Game?[] { null }.Concat(GameCatalog.All))
        {
            var tab = new Button
            {
                Content = game?.Name ?? "All",
                Tag = game,
                FontSize = 12,
                Height = 26,
                Padding = new Thickness(12, 0, 12, 0),
                BorderThickness = new Thickness(0),
                CornerRadius = new CornerRadius(6),
            };
            tab.Click += (_, _) =>
            {
                _filter = game;
                UpdateFilters();
                Render(forceBottom: true);
            };
            Filters.Children.Add(tab);
        }
        UpdateFilters();
    }

    void UpdateFilters()
    {
        foreach (var tab in Filters.Children.OfType<Button>())
        {
            bool on = tab.Tag == _filter;
            tab.Background = on ? (Brush)Application.Current.Resources["DrCard"] : new SolidColorBrush(Microsoft.UI.Colors.Transparent);
            tab.FontWeight = on ? Microsoft.UI.Text.FontWeights.SemiBold : Microsoft.UI.Text.FontWeights.Normal;
            tab.Foreground = (Brush)Application.Current.Resources[on ? "DrText" : "DrText2"];
            AutomationProperties.SetItemStatus(tab, on ? "Selected" : "");
        }
    }

    // ---------- Reading the log ----------

    List<Entry> _all = [];

    void ReloadIfChanged(bool forceBottom = false)
    {
        var file = new FileInfo(AppPaths.LogFile);
        long length = file.Exists ? file.Length : 0;
        var written = file.Exists ? file.LastWriteTimeUtc : default;
        if (length == _lastLength && written == _lastWrite && !forceBottom) return;
        _lastLength = length;
        _lastWrite = written;

        string[] raw = [];
        try
        {
            if (file.Exists)
            {
                // Shared read: the background task may be writing to it right now.
                using var stream = new FileStream(AppPaths.LogFile, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
                using var reader = new StreamReader(stream);
                raw = reader.ReadToEnd().Split('\n', StringSplitOptions.RemoveEmptyEntries).Select(l => l.TrimEnd('\r')).ToArray();
            }
        }
        catch (IOException)
        {
            return; // try again on the next tick
        }

        _all = Parse(raw);
        Render(forceBottom);
    }

    static List<Entry> Parse(string[] lines)
    {
        var entries = new List<Entry>(lines.Length);
        DateOnly day = default;
        foreach (var line in lines)
        {
            var m = LinePattern.Match(line);
            if (!m.Success)
            {
                // A message that ran over several lines: keep it with the one before.
                entries.Add(new Entry(day, "", "", 0, [(line, StepColor)], entries.LastOrDefault()?.Games ?? [], line));
                continue;
            }
            day = DateOnly.ParseExact(m.Groups[1].Value, "yyyy-MM-dd", CultureInfo.InvariantCulture);
            entries.Add(ParseMessage(day, m.Groups[2].Value, m.Groups[3].Value, line));
        }
        return entries;
    }

    static Entry ParseMessage(DateOnly day, string time, string message, string raw)
    {
        // A step inside a check: "  Genshin Impact: Opening the check-in page…"
        if (message.StartsWith("  "))
        {
            string step = message.Trim();
            var game = GameCatalog.All.FirstOrDefault(g => step.StartsWith(g.Name + ": "));
            if (game is not null) step = step[(game.Name.Length + 2)..];
            return new Entry(day, time, "", 0, [("  " + step, StepColor)], game is null ? [] : [game], raw);
        }

        if (message.StartsWith("Background run: "))
        {
            var games = GameCatalog.All.Where(g => message.Contains(g.Name)).ToArray();
            var parts = new List<(string, uint)> { ("hourly run: ", TextColor) };
            for (int i = 0; i < games.Length; i++)
            {
                if (i > 0) parts.Add((", ", TextColor));
                parts.Add((games[i].Name, GameColor(games[i])));
            }
            return new Entry(day, time, "Background", NeutralSource, parts, games, raw);
        }

        if (message.StartsWith("Check from the app: "))
        {
            var games = GameCatalog.All.Where(g => message.Contains(g.Name)).ToArray();
            var parts = new List<(string, uint)> { ("check now: ", TextColor) };
            parts.AddRange(games.Select(g => (g.Name, GameColor(g))));
            return new Entry(day, time, "App", NeutralSource, parts, games, raw);
        }

        if (message.StartsWith("Background run failed"))
            return new Entry(day, time, "Background", NeutralSource, [(message["Background run ".Length..], FailedColor)], [], raw);

        if (message.StartsWith("Onboarding: signed in to "))
        {
            var game = GameCatalog.All.FirstOrDefault(g => message.Contains(g.Name));
            List<(string, uint)> parts = game is null
                ? [(message["Onboarding: ".Length..], TextColor)]
                : [("signed in to ", TextColor), (game.Name, GameColor(game))];
            return new Entry(day, time, "Setup", NeutralSource, parts, game is null ? [] : [game], raw);
        }

        var owner = GameCatalog.All.FirstOrDefault(g => message.StartsWith(g.Name + ": "));
        if (owner is not null)
        {
            string rest = message[(owner.Name.Length + 2)..];
            var r = ResultPattern.Match(rest);
            List<(string, uint)> parts;
            if (r.Success)
            {
                string detail = r.Groups[2].Value.Trim();
                var (word, color) = r.Groups[1].Value switch
                {
                    "CheckedIn" => ("claimed", Claimed),
                    "AlreadyDone" => ("already claimed", AlreadyClaimed),
                    "NeedsLogin" => ("sign in needed", NeedsYou),
                    "NeedsUser" => ("needs you", NeedsYou),
                    _ => ("failed", FailedColor),
                };
                parts = [(word, color)];
                // "Claimed." and "Already claimed." only repeat the word before them.
                if (detail.Length > 0 && detail is not ("Claimed." or "Already claimed."))
                    parts.Add(("  " + detail, TextColor));
            }
            else
            {
                parts = [(rest, rest.StartsWith("failed") ? FailedColor : TextColor)];
            }
            return new Entry(day, time, owner.Name, GameColor(owner), parts, [owner], raw);
        }

        return new Entry(day, time, "Dailyring", NeutralSource, [(message, TextColor)], [], raw);
    }

    // ---------- Drawing ----------

    void Render(bool forceBottom)
    {
        bool atBottom = forceBottom || Scroller.VerticalOffset >= Scroller.ScrollableHeight - 24;

        _shown = (_filter is null ? _all : _all.Where(e => e.Games.Contains(_filter)).ToList())
            .TakeLast(MaxLines).ToList();

        Lines.Children.Clear();
        DateOnly? day = null;
        foreach (var e in _shown)
        {
            if (e.Time.Length > 0 && e.Day != day)
            {
                day = e.Day;
                Lines.Children.Add(Text($"── {e.Day.ToDateTime(TimeOnly.MinValue):dddd, d MMMM} " + new string('─', 26), TimeColor));
            }
            Lines.Children.Add(Row(e));
        }
        if (_shown.Count == 0)
            Lines.Children.Add(Text(_filter is null ? "Nothing yet. Checks show up here as they happen." : $"Nothing for {_filter.Name} yet.", TimeColor));

        if (atBottom)
        {
            Lines.UpdateLayout();
            Scroller.UpdateLayout();
            Scroller.ChangeView(null, Scroller.ScrollableHeight, null, disableAnimation: true);
        }
    }

    static TextBlock Text(string text, uint color) => new()
    {
        Text = text,
        FontFamily = Mono,
        FontSize = 12.5,
        LineHeight = 21,
        Foreground = Ui.Brush(color),
        TextWrapping = TextWrapping.NoWrap,
    };

    static Grid Row(Entry e)
    {
        var row = new Grid();
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(68) });  // 9 characters
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(124) }); // 16 characters
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });

        row.Children.Add(Text(e.Time, TimeColor));
        var source = Text(e.Source, e.SourceColor);
        Grid.SetColumn(source, 1);
        row.Children.Add(source);

        var message = Text("", TextColor);
        message.TextWrapping = TextWrapping.Wrap;
        message.IsTextSelectionEnabled = true;
        foreach (var (text, color) in e.Message)
            message.Inlines.Add(new Run { Text = text, Foreground = Ui.Brush(color) });
        Grid.SetColumn(message, 2);
        row.Children.Add(message);
        return row;
    }

    // ---------- Actions ----------

    async void Copy_Click(object sender, RoutedEventArgs e)
    {
        var package = new DataPackage();
        package.SetText(string.Join(Environment.NewLine, _shown.Select(x => x.Raw)));
        Clipboard.SetContent(package);

        CopyIcon.Glyph = "";
        CopyText.Text = "Copied";
        await Task.Delay(1500);
        CopyIcon.Glyph = "";
        CopyText.Text = "Copy";
    }

    void Back_Click(object sender, RoutedEventArgs e) => BackRequested?.Invoke(this, EventArgs.Empty);
}
