using System.Collections.Concurrent;
using System.Globalization;
using System.Windows;
using System.Windows.Media;

namespace UsbSaverForBeyond;

internal enum HAlign { Left, Center, Right }

internal enum VAlign { Top, Center, Bottom }

/// <summary>Fluent 2 dark theme values and the font.</summary>
internal static class Theme
{
    public static readonly Color Background = Rgb(0x1f1f1f);
    public static readonly Color Card = Rgb(0x292929);
    public static readonly Color Tag = Rgb(0x3d3d3d);
    public static readonly Color Text = Rgb(0xffffff);
    public static readonly Color Text2 = Rgb(0xd6d6d6);
    public static readonly Color Text3 = Rgb(0xadadad);
    public static readonly Color TextDisabled = Rgb(0x808080);
    public static readonly Color Line = Rgb(0x525252);
    public static readonly Color Edge = Rgb(0xadadad);
    public static readonly Color Selected = Rgb(0x115ea3);
    public static readonly Color Accent = Rgb(0x62abf5);
    public static readonly Color On = Rgb(0x0e700e);
    public static readonly Color Off = Rgb(0x8a3707);
    public static readonly Color Warning = Rgb(0xf08040);
    public static readonly Color Future = Rgb(0x333333);
    public static readonly Color Hover = Rgb(0x383838);

    public const double Row = 44; // height of a control
    public const double Gap = 4; // between rows, so that a shaking laser does not reach the next one
    public const double WindowWidth = 1200, WindowHeight = 800;
    public const double LabelWidth = 208, LeftWidth = 440;

    public static readonly FontFamily Font = new("Segoe UI, Yu Gothic UI");
    private static readonly Typeface Regular = new(Font, FontStyles.Normal, FontWeights.Normal, FontStretches.Normal);
    private static readonly Typeface SemiBold = new(Font, FontStyles.Normal, FontWeights.SemiBold, FontStretches.Normal);
    private static readonly ConcurrentDictionary<Color, SolidColorBrush> Brushes = new();

    private static Color Rgb(int rgb) => Color.FromRgb((byte)(rgb >> 16), (byte)(rgb >> 8), (byte)rgb);

    public static SolidColorBrush Brush(Color color) =>
        Brushes.GetOrAdd(color, static c =>
        {
            var brush = new SolidColorBrush(c);
            brush.Freeze();
            return brush;
        });

    public static Pen Pen(Color color, double thickness, bool round = false)
    {
        var pen = new Pen(Brush(color), thickness);
        if (round)
        {
            pen.StartLineCap = PenLineCap.Round;
            pen.EndLineCap = PenLineCap.Round;
            pen.LineJoin = PenLineJoin.Round;
        }
        return pen;
    }

    public static FormattedText Format(string text, bool bold = false, double size = 20, Color? color = null) =>
        new(text, CultureInfo.InvariantCulture, FlowDirection.LeftToRight, bold ? SemiBold : Regular, size,
            Brush(color ?? Text), 1.0);

    public static double Width(string text, bool bold = false, double size = 20) =>
        text.Length == 0 ? 0 : Format(text, bold, size).WidthIncludingTrailingWhitespace;

    /// <summary>Text width rounded to whole pixels.</summary>
    public static int Px(string text, bool bold = false, double size = 20) =>
        (int)Math.Floor(Width(text, bold, size) + 0.5);

    /// <summary>Height of one line of text in whole pixels (27 for size 20, 43 for size 32).</summary>
    public static int LineHeight(bool bold = false, double size = 20) =>
        (int)Math.Ceiling(Format("あ", bold, size).Height - 0.001);

    public static void DrawText(DrawingContext dc, string text, Rect box, HAlign h = HAlign.Left,
        VAlign v = VAlign.Center, Color? color = null, bool bold = false, double size = 20,
        double maxWidth = double.PositiveInfinity)
    {
        if (text.Length == 0) return;
        var formatted = Format(text, bold, size, color);
        if (formatted.WidthIncludingTrailingWhitespace > maxWidth && maxWidth >= 0)
        {
            formatted.MaxTextWidth = maxWidth;
            formatted.MaxLineCount = 1;
            formatted.Trimming = TextTrimming.CharacterEllipsis;
        }
        var width = formatted.WidthIncludingTrailingWhitespace;
        var x = h switch
        {
            HAlign.Left => box.X,
            HAlign.Center => box.X + (box.Width - width) / 2,
            _ => box.Right - width,
        };
        var y = v switch
        {
            VAlign.Top => box.Y,
            VAlign.Center => box.Y + (box.Height - formatted.Height) / 2,
            _ => box.Bottom - formatted.Height,
        };
        dc.DrawText(formatted, new Point(x, y));
    }
}
