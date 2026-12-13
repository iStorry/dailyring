using Microsoft.UI;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Shapes;
using Path = Microsoft.UI.Xaml.Shapes.Path;
using Windows.Foundation;
using Windows.UI;

namespace Dailyring;

static class Ui
{
    public static Color Rgb(uint rgb) => ColorHelper.FromArgb(255, (byte)(rgb >> 16), (byte)(rgb >> 8), (byte)rgb);

    public static SolidColorBrush Brush(uint rgb) => new(Rgb(rgb));

    /// <summary>A game's placeholder tile (until its real icon loads): background, symbol colour, symbol.</summary>
    public static (uint Back, uint Fore, string Glyph) Tile(Game g) =>
        g == GameCatalog.Genshin ? (0xFAEEDAu, 0x854F0Bu, "") : (0xEEEDFEu, 0x3C3489u, "");

    /// <summary>"13:05" today, otherwise as <see cref="When"/>.</summary>
    public static string ShortWhen(DateTimeOffset t) =>
        t.ToLocalTime().Date == DateTime.Today ? t.ToLocalTime().ToString("HH:mm") : When(t);

    /// <summary>"today 13:05", "tomorrow 01:05", "Mon 04:05" (within a week), else "Dec 20 04:05".</summary>
    public static string When(DateTimeOffset t)
    {
        var local = t.ToLocalTime();
        var today = DateTime.Today;
        int days = (local.Date - today).Days;
        string day = days switch
        {
            0 => "today",
            1 => "tomorrow",
            -1 => "yesterday",
            > 1 and < 7 => local.ToString("ddd"),
            _ => local.ToString("MMM d"),
        };
        return $"{day} {local:HH:mm}";
    }

    /// <summary>
    /// Draws the reward ring into <paramref name="canvas"/> on the orange panel: a deep orange track and one
    /// cream segment per claimed game, the gaps centred at the top (and bottom for two games).
    /// Track and segments share one centre line of radius <paramref name="r"/>, as in the design.
    /// <paramref name="gap"/> is the space between segments' rounded ends, in pixels.
    /// </summary>
    const uint RingTrack = 0xA3320A, RingFill = 0xFFEDD8;

    public static void DrawRing(Canvas canvas, double size, double r, double thickness, double gap, int total, int done)
    {
        canvas.Children.Clear();
        canvas.Width = canvas.Height = size;
        double c = size / 2;

        canvas.Children.Add(Circle(c, r, thickness, RingTrack));
        if (total <= 0 || done <= 0) return;
        if (total == 1)
        {
            canvas.Children.Add(Circle(c, r, thickness, RingFill));
            return;
        }

        // Round caps reach half the thickness past each end, so the arc stops short by that much on both sides.
        double gapDeg = (gap + thickness) / r * 180 / Math.PI;
        double span = 360.0 / total;
        for (int i = 0; i < Math.Min(done, total); i++)
        {
            double a0 = -90 + i * span + gapDeg / 2, a1 = -90 + (i + 1) * span - gapDeg / 2;
            canvas.Children.Add(Arc(c, r, a0, a1, thickness));
        }
    }

    /// <summary>A circle whose stroke is centred on radius <paramref name="r"/> (an Ellipse would draw it inside its bounds).</summary>
    static Path Circle(double c, double r, double thickness, uint color) => new()
    {
        Data = new EllipseGeometry { Center = new Point(c, c), RadiusX = r, RadiusY = r },
        Stroke = Brush(color),
        StrokeThickness = thickness,
    };
    static Path Arc(double c, double r, double fromDeg, double toDeg, double thickness)
    {
        Point At(double deg) => new(c + r * Math.Cos(deg * Math.PI / 180), c + r * Math.Sin(deg * Math.PI / 180));

        var figure = new PathFigure { StartPoint = At(fromDeg), IsClosed = false };
        figure.Segments.Add(new ArcSegment
        {
            Point = At(toDeg),
            Size = new Size(r, r),
            SweepDirection = SweepDirection.Clockwise,
            IsLargeArc = toDeg - fromDeg > 180,
        });
        var geometry = new PathGeometry();
        geometry.Figures.Add(figure);

        return new Path
        {
            Data = geometry,
            Stroke = Brush(RingFill),
            StrokeThickness = thickness,
            StrokeStartLineCap = PenLineCap.Round,
            StrokeEndLineCap = PenLineCap.Round,
        };
    }
}
