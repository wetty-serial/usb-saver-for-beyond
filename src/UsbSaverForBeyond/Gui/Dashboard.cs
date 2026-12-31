using System.Diagnostics;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;

namespace UsbSaverForBeyond;

/// <summary>Shows the page on the SteamVR dashboard and turns the laser into input.</summary>
internal sealed class Dashboard
{
    private const int FrameMs = 33;
    private const double ActiveS = 0.3; // keep drawing this long after the laser moved, then only when Refresh is called
    private const int Width = (int)Theme.WindowWidth, Height = (int)Theme.WindowHeight;
    private const int FrameBytes = Width * Height * 4;

    private readonly MainPage _page;
    private readonly RenderTargetBitmap _bitmap = new(Width, Height, 96, 96, PixelFormats.Pbgra32);
    private readonly DispatcherTimer _timer;
    private byte[] _last = [];
    private byte[] _work = new byte[FrameBytes];
    private bool _visible;
    private FrameworkElement? _pressed;
    private ILaserTarget? _hovered;
    private double _activeUntil;

    public Dashboard(MainPage page, Action<byte[], int, int> sendFrame)
    {
        _page = page;
        SendFrame = sendFrame;
        _timer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(FrameMs) };
        _timer.Tick += (_, _) => Tick();
    }

    internal Action<byte[], int, int> SendFrame { get; set; }

    internal bool Visible => _visible;

    internal bool TimerActive => _timer.IsEnabled;

    internal double ActiveUntil
    {
        get => _activeUntil;
        set => _activeUntil = value;
    }

    private static double Now => (double)Stopwatch.GetTimestamp() / Stopwatch.Frequency;

    public void SetVisible(bool visible)
    {
        _last = []; // the other side may have restarted
        _visible = visible;
        if (!visible)
        {
            Mouse(LaserKind.Leave, -1, -1);
            _timer.Stop();
        }
        Refresh();
    }

    /// <summary>Call after the page has changed.</summary>
    public void Refresh()
    {
        if (_visible) Render();
    }

    internal void Tick()
    {
        Render();
        if (Now >= _activeUntil) _timer.Stop();
    }

    internal void Render()
    {
        _page.PrepareLayout();
        _bitmap.Clear();
        _bitmap.Render(_page);
        _bitmap.CopyPixels(_work, Width * 4, 0);
        if (_work.AsSpan().SequenceEqual(_last)) return;
        var old = _last;
        _last = _work;
        _work = old.Length == FrameBytes ? old : new byte[FrameBytes];
        SendFrame(_last, Width, Height);
    }

    public void Mouse(LaserKind kind, double x, double y)
    {
        if (_visible)
        {
            _activeUntil = Now + ActiveS;
            if (!_timer.IsEnabled) _timer.Start();
        }
        if (kind == LaserKind.Leave)
        {
            // No "up" arrives when the button is released outside, so let go here. The position is
            // outside of every control: a slider keeps its value and a button is not clicked.
            kind = LaserKind.Up;
            x = -1;
            y = -1;
        }
        if (kind == LaserKind.Down && _pressed is not null) Mouse(LaserKind.Leave, -1, -1);
        var point = new Point(Math.Round(x), Math.Round(y));
        var target = _pressed ?? Hit(point);
        SetHover(x >= 0 && target is ILaserTarget laser ? laser : null);
        if (kind == LaserKind.Down) _pressed = target;
        else if (kind == LaserKind.Up)
        {
            target = _pressed;
            _pressed = null;
        }
        if (target is not ILaserTarget control) return;
        var local = _page.TranslatePoint(point, target);
        if (kind == LaserKind.Down) control.Press(local);
        else if (kind == LaserKind.Move) control.Drag(local);
        else control.Release(local);
    }

    private FrameworkElement? Hit(Point point)
    {
        if (point.X < 0 || point.Y < 0 || point.X >= Width || point.Y >= Height) return null;
        // The hidden page keeps its old geometry, so the whole subtree is skipped rather than hit-tested.
        Visual? visual = null;
        VisualTreeHelper.HitTest(
            _page,
            node => node is UIElement { Visibility: not Visibility.Visible }
                ? HitTestFilterBehavior.ContinueSkipSelfAndChildren
                : HitTestFilterBehavior.Continue,
            result =>
            {
                visual = result.VisualHit as Visual;
                return HitTestResultBehavior.Stop;
            },
            new PointHitTestParameters(point));
        DependencyObject? node = visual;
        FrameworkElement? top = null;
        while (node is not null)
        {
            if (node is ILaserTarget target) return target as FrameworkElement;
            if (node is FrameworkElement element) top ??= element;
            node = node is Visual parent ? VisualTreeHelper.GetParent(parent) : LogicalTreeHelper.GetParent(node);
        }
        return ReferenceEquals(top, _page) ? null : top;
    }

    private void SetHover(ILaserTarget? target)
    {
        if (ReferenceEquals(_hovered, target)) return;
        if (_hovered is not null) _hovered.IsLaserOver = false;
        _hovered = target;
        if (_hovered is not null) _hovered.IsLaserOver = true;
    }
}
