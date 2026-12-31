using System.IO;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace UsbSaverForBeyond.Tests;

/// <summary>The engine as the screen sees it, with the same settings object that the screen edits.</summary>
internal sealed class FakeEngine : IEngine
{
    public FakeEngine(Settings? settings = null) => Settings = settings ?? new Settings();

    public Settings Settings { get; }
    public List<bool> RegisterUsbCalls { get; } = [];
    public List<bool> RegisterEyeCalls { get; } = [];
    public int ApplyAutostartCalls { get; private set; }
    public List<double> TickTimes { get; } = [];
    public AppState? NextState { get; set; }

    public AppState Tick(double now)
    {
        TickTimes.Add(now);
        return NextState ?? throw new InvalidOperationException("NextState is not set");
    }

    public void RegisterUsb(bool on) => RegisterUsbCalls.Add(on);

    public void RegisterEye(bool on) => RegisterEyeCalls.Add(on);

    public void ApplyAutostart() => ApplyAutostartCalls++;
}

/// <summary>States of the app to show on the screen.</summary>
internal static class States
{
    public static readonly UsbCamera Face = new("HTC Multimedia Camera", "0BB4:0321");
    public static readonly UsbCamera Face2 = new("USB Camera", "1234:5678");
    public static readonly UsbCamera Bigeye = new("Bigeye", UsbIds.Eye);

    private static readonly CameraDecision On = new(true, Reason.Normal);
    private static readonly CameraDecision OffAlone = new(false, Reason.Alone);

    public static AppState Talking() => new(
        new Snapshot
        {
            VrchatRunning = true, Muted = false, Afk = false, Others = 12, BoardTemp = 72.7, ForecastTemp = 76.0,
            ImuLoss = 1.2, FrameDrop = 0.0,
        },
        new Decision(80, FanReason.Forecast, On, On, DropCause.Unknown),
        true, [Face, Face2, Bigeye], CameraState.On, CameraState.On, null, Rise(72.7), Registration.On,
        Registration.On);

    public static AppState Alone() => new(
        new Snapshot
        {
            VrchatRunning = true, Muted = false, Afk = false, Others = 0, BoardTemp = 57.2, ImuLoss = 0.4,
            FrameDrop = 0.0,
        },
        new Decision(100, FanReason.Alone, OffAlone, OffAlone, DropCause.Unknown),
        true, [Face, Bigeye], CameraState.Off, CameraState.Off, null, WithGap(57.2), Registration.On,
        Registration.On);

    public static AppState Unregistered() => new(
        new Snapshot(),
        new Decision(60, FanReason.Normal, On, On, DropCause.Unknown),
        false, [], CameraState.Unregistered, CameraState.Unregistered, null, [], Registration.Unregistered,
        Registration.Unregistered);

    public static AppState Stopped() => new(
        new Snapshot(),
        new Decision(60, FanReason.Normal, On, On, DropCause.Unknown),
        false, [], CameraState.Missing, CameraState.Missing, null, [], Registration.Unused,
        Registration.Unregistered);

    /// <summary>Oldest first: the curve rises to the target.</summary>
    public static IReadOnlyList<TempSample> Rise(double target, int count = 36, double span = 180, double delta = 6)
    {
        var list = new List<TempSample>();
        for (var i = 0; i < count; i++)
        {
            var t = i / (double)(count - 1);
            list.Add(new TempSample(span * (1 - t), target - delta + delta * t));
        }
        return list;
    }

    /// <summary>Oldest first, with a gap of more than 45 s where the headset was off.</summary>
    public static IReadOnlyList<TempSample> WithGap(double target)
    {
        var list = new List<TempSample>();
        for (var i = 0; i < 7; i++) list.Add(new TempSample(300 - 10 * i, target - 3 + 0.5 * i));
        for (var i = 0; i < 12; i++)
        {
            var t = i / 11.0;
            list.Add(new TempSample(90 * (1 - t), target - 1.5 + 1.5 * t));
        }
        return list;
    }
}

internal static class Gui
{
    public static MainPage NewPage(FakeEngine engine, Action? save = null) => new(engine, save ?? (() => { }));

    public static Dashboard NewDashboard(MainPage page, Action<byte[], int, int>? send = null) =>
        new(page, send ?? ((_, _, _) => { }));

    public static Check Check(MainPage page, string text, int occurrence = 0) =>
        page.Checks.Where(c => c.Text == text).ElementAt(occurrence);

    public static void Click(FrameworkElement element, double? x = null, double? y = null)
    {
        if (element is not ILaserTarget target) throw new InvalidOperationException("not an ILaserTarget");
        var point = new Point(x ?? element.RenderSize.Width / 2, y ?? element.RenderSize.Height / 2);
        target.Press(point);
        target.Release(point);
    }

    public static void ClickSegment(Segments segments, int index) =>
        Click(segments, (index + 0.5) * segments.RenderSize.Width / segments.Texts.Length, 22);

    public static Point PagePoint(MainPage page, FrameworkElement element, double? x = null, double? y = null) =>
        element.TranslatePoint(new Point(x ?? element.RenderSize.Width / 2, y ?? element.RenderSize.Height / 2), page);

    public static Point SegmentPoint(MainPage page, Segments segments, int index, double? y = null) =>
        PagePoint(page, segments, (index + 0.5) * segments.RenderSize.Width / segments.Texts.Length, y ?? 22);

    public static Rect Bounds(MainPage page, FrameworkElement element) =>
        element.TransformToAncestor(page).TransformBounds(new Rect(0, 0, element.RenderSize.Width, element.RenderSize.Height));

    public static IEnumerable<T> Descendants<T>(DependencyObject root) where T : DependencyObject
    {
        for (var i = 0; i < VisualTreeHelper.GetChildrenCount(root); i++)
        {
            var child = VisualTreeHelper.GetChild(root, i);
            if (child is T match) yield return match;
            foreach (var nested in Descendants<T>(child)) yield return nested;
        }
    }

    public static bool Shown(DependencyObject node, DependencyObject root)
    {
        for (var current = node; current is not null; current = current is Visual visual ? VisualTreeHelper.GetParent(visual) : null)
        {
            if (current == root) return true;
            if (current is FrameworkElement { Visibility: not Visibility.Visible }) return false;
        }
        return false;
    }

    private static byte[] Frame(MainPage page)
    {
        page.PrepareLayout();
        var bitmap = new RenderTargetBitmap((int)Theme.WindowWidth, (int)Theme.WindowHeight, 96, 96,
            PixelFormats.Pbgra32);
        bitmap.Render(page);
        var bytes = new byte[(int)Theme.WindowWidth * (int)Theme.WindowHeight * 4];
        bitmap.CopyPixels(bytes, (int)Theme.WindowWidth * 4, 0);
        return bytes;
    }

    public static byte[] Pixels(MainPage page) => Frame(page);

    public static void SavePng(MainPage page, string path)
    {
        page.PrepareLayout();
        var bitmap = new RenderTargetBitmap((int)Theme.WindowWidth, (int)Theme.WindowHeight, 96, 96,
            PixelFormats.Pbgra32);
        bitmap.Render(page);
        var encoder = new PngBitmapEncoder();
        encoder.Frames.Add(BitmapFrame.Create(bitmap));
        using var stream = File.Create(path);
        encoder.Save(stream);
    }
}
