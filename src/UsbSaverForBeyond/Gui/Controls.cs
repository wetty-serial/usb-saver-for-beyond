using System.Windows;
using System.Windows.Automation;
using System.Windows.Input;
using System.Windows.Media;
using static UsbSaverForBeyond.Words;

namespace UsbSaverForBeyond;

/// <summary>Operated either by the real mouse or by the SteamVR laser through the Dashboard.</summary>
internal interface ILaserTarget
{
    bool IsLaserOver { get; set; }
    void Press(Point p);
    void Drag(Point p);
    void Release(Point p);
}

/// <summary>Common mouse, focus and laser handling. A disabled control ignores everything.</summary>
internal abstract class GuiControl : FrameworkElement, ILaserTarget
{
    private bool _laserOver;
    private bool _mouseDown;

    protected GuiControl()
    {
        Focusable = true;
        KeyboardNavigation.SetIsTabStop(this, true);
        FocusVisualStyle = null;
        Cursor = Cursors.Hand;
        IsEnabledChanged += (_, _) => InvalidateVisual();
    }

    public bool IsLaserOver
    {
        get => _laserOver;
        set
        {
            if (_laserOver == value) return;
            _laserOver = value;
            InvalidateVisual();
        }
    }

    protected bool Lit => IsEnabled && (IsLaserOver || IsMouseOver || IsKeyboardFocused);

    protected bool Inside(Point p) =>
        p.X >= 0 && p.Y >= 0 && p.X < RenderSize.Width && p.Y < RenderSize.Height;

    protected override HitTestResult? HitTestCore(PointHitTestParameters hitTestParameters) =>
        ShownAndInside(hitTestParameters.HitPoint)
            ? new PointHitTestResult(this, hitTestParameters.HitPoint)
            : null;

    /// <summary>A collapsed page keeps its old geometry; it must not catch the laser.</summary>
    private bool ShownAndInside(Point p)
    {
        if (!Inside(p)) return false;
        for (DependencyObject? node = this; node is not null;
             node = node is Visual visual ? VisualTreeHelper.GetParent(visual) : null)
            if (node is UIElement { Visibility: not Visibility.Visible }) return false;
        return true;
    }

    protected override void OnMouseLeftButtonDown(MouseButtonEventArgs e)
    {
        if (!IsEnabled) return;
        var p = e.GetPosition(this);
        if (!Inside(p)) return;
        Focus();
        _mouseDown = true;
        CaptureMouse();
        Press(p);
        e.Handled = true;
    }

    protected override void OnMouseMove(MouseEventArgs e)
    {
        if (IsEnabled) Drag(e.GetPosition(this));
    }

    protected override void OnMouseLeftButtonUp(MouseButtonEventArgs e)
    {
        if (!IsEnabled) return;
        var p = e.GetPosition(this);
        _mouseDown = false;
        if (IsMouseCaptured) ReleaseMouseCapture();
        Release(p);
        e.Handled = true;
    }

    protected override void OnLostMouseCapture(MouseEventArgs e)
    {
        base.OnLostMouseCapture(e);
        if (!_mouseDown) return;
        // The button was released somewhere the control cannot see: treat it as outside.
        _mouseDown = false;
        if (IsEnabled) Release(new Point(-1, -1));
    }

    protected override void OnKeyDown(KeyEventArgs e)
    {
        if (IsEnabled && HandleKey(e.Key, e.IsRepeat))
        {
            e.Handled = true;
            return;
        }
        base.OnKeyDown(e);
    }

    /// <summary>Space for buttons and checks, arrow keys for sliders and segments. Returns true when handled.</summary>
    internal virtual bool HandleKey(Key key, bool repeat) => false;

    public abstract void Press(Point p);
    public abstract void Drag(Point p);
    public abstract void Release(Point p);
}

internal enum LabelStyle { Normal, Title, Value, Figure, Muted, Tag }

internal enum TagKind { None, On, Off }

/// <summary>One of the texts of the screen, styled by its role.</summary>
internal sealed class TextLabel : FrameworkElement
{
    private string _text;
    private LabelStyle _style;
    private TagKind _tagKind;
    private bool _over;
    private HAlign _align = HAlign.Left;

    public TextLabel(string text = "", LabelStyle style = LabelStyle.Normal)
    {
        _text = text;
        _style = style;
        IsEnabledChanged += (_, _) => InvalidateVisual();
    }

    public string Text
    {
        get => _text;
        set
        {
            if (_text == value) return;
            _text = value;
            InvalidateMeasure();
            InvalidateVisual();
        }
    }

    public LabelStyle Role
    {
        get => _style;
        set
        {
            if (_style == value) return;
            _style = value;
            InvalidateMeasure();
            InvalidateVisual();
        }
    }

    public TagKind TagKind
    {
        get => _tagKind;
        set
        {
            if (_tagKind == value) return;
            _tagKind = value;
            InvalidateVisual();
        }
    }

    /// <summary>Shown in the warning colour, bold: the forecast is over the limit.</summary>
    public bool Over
    {
        get => _over;
        set
        {
            if (_over == value) return;
            _over = value;
            InvalidateMeasure();
            InvalidateVisual();
        }
    }

    public HAlign Align
    {
        get => _align;
        set
        {
            if (_align == value) return;
            _align = value;
            InvalidateVisual();
        }
    }

    private bool Bold => _style switch
    {
        LabelStyle.Title or LabelStyle.Value or LabelStyle.Figure => true,
        LabelStyle.Muted => _over,
        _ => false,
    };

    private double FontSize => _style == LabelStyle.Figure ? 32 : 20;

    protected override Size MeasureOverride(Size availableSize)
    {
        double width = _style == LabelStyle.Tag
            ? (int)Math.Ceiling(Theme.Width(_text, bold: true) - 0.05) + 34
            : Theme.Px(_text, Bold, FontSize);
        double height = _style == LabelStyle.Tag ? 32 : Theme.LineHeight(Bold, FontSize);
        if (!double.IsNaN(Width)) width = Width;
        if (!double.IsNaN(Height)) height = Height;
        return new Size(width, height);
    }

    protected override void OnRender(DrawingContext dc)
    {
        var w = RenderSize.Width;
        var h = RenderSize.Height;
        if (_style == LabelStyle.Tag)
        {
            var fill = _tagKind switch { TagKind.On => Theme.On, TagKind.Off => Theme.Off, _ => Theme.Tag };
            dc.DrawRoundedRectangle(Theme.Brush(fill), null, new Rect(0, 0, w, h), 4, 4);
            Theme.DrawText(dc, _text, new Rect(0, 0, w, h), HAlign.Center, VAlign.Center, Theme.Text, bold: true);
            return;
        }
        var color = _style switch
        {
            LabelStyle.Title => Theme.Text,
            LabelStyle.Figure => Theme.Text,
            LabelStyle.Value => IsEnabled ? Theme.Text : Theme.TextDisabled,
            LabelStyle.Muted => _over ? Theme.Warning : Theme.Text3,
            _ => IsEnabled ? Theme.Text2 : Theme.TextDisabled,
        };
        Theme.DrawText(dc, _text, new Rect(0, 0, w, h), _align, VAlign.Center, color, Bold, FontSize);
    }
}

internal sealed class Check : GuiControl
{
    private const double Box = 28, Gap = 12;
    private string _text;
    private bool _checked;
    private bool _pressed;

    public Check(string text)
    {
        _text = text;
        AutomationProperties.SetName(this, text);
    }

    public event Action<bool>? Changed;

    public string Text
    {
        get => _text;
        set
        {
            if (_text == value) return;
            _text = value;
            AutomationProperties.SetName(this, value);
            InvalidateMeasure();
            InvalidateVisual();
        }
    }

    public bool Checked
    {
        get => _checked;
        set
        {
            if (_checked == value) return;
            _checked = value;
            InvalidateVisual();
        }
    }

    protected override Size MeasureOverride(Size availableSize)
    {
        var width = double.IsNaN(Width) ? Box + Gap + Theme.Px(_text) + 4 : Width;
        var height = double.IsNaN(Height) ? Theme.Row : Height;
        return new Size(width, height);
    }

    protected override void OnRender(DrawingContext dc)
    {
        var w = RenderSize.Width;
        var h = RenderSize.Height;
        var lit = Lit;
        var enabled = IsEnabled;
        if (lit) dc.DrawRoundedRectangle(Theme.Brush(Theme.Hover), null, new Rect(0, 0, w, h), 4, 4);
        var top = (h - Box) / 2;
        var box = new Rect(1, top + 1, Box - 2, Box - 2);
        var edge = lit ? Theme.Text : enabled ? Theme.Edge : Theme.Line;
        if (_checked)
        {
            var fill = enabled ? Theme.Accent : edge;
            dc.DrawRoundedRectangle(Theme.Brush(fill), lit ? Theme.Pen(edge, 2) : null, box, 4, 4);
            var tick = new StreamGeometry();
            using (var c = tick.Open())
            {
                c.BeginFigure(new Point(7, top + 14.5), false, false);
                c.PolyLineTo([new Point(12, top + 19.5), new Point(21, top + 9)], true, true);
            }
            dc.DrawGeometry(null, Theme.Pen(Theme.Background, 3, round: true), tick);
        }
        else
        {
            dc.DrawRoundedRectangle(null, Theme.Pen(edge, 2), box, 4, 4);
        }
        Theme.DrawText(dc, _text, new Rect(Box + Gap, 0, Math.Max(0, w - Box - Gap), h), HAlign.Left, VAlign.Center,
            enabled ? Theme.Text : Theme.TextDisabled);
    }

    public override void Press(Point p)
    {
        if (IsEnabled && Inside(p)) _pressed = true;
    }

    public override void Drag(Point p)
    {
    }

    public override void Release(Point p)
    {
        if (!IsEnabled)
        {
            _pressed = false;
            return;
        }
        var click = _pressed && Inside(p);
        _pressed = false;
        if (click) Toggle();
    }

    private void Toggle()
    {
        Checked = !Checked;
        Changed?.Invoke(Checked);
    }

    internal override bool HandleKey(Key key, bool repeat)
    {
        if (key != Key.Space || repeat) return false;
        Toggle();
        return true;
    }
}

internal enum ButtonKind { Normal, Danger }

internal sealed class Button : GuiControl
{
    private string _text;
    private ButtonKind _kind;
    private bool _pressed;
    private Point _point;

    public Button(string text)
    {
        _text = text;
        AutomationProperties.SetName(this, text);
    }

    public event Action? Clicked;

    public string Text
    {
        get => _text;
        set
        {
            if (_text == value) return;
            _text = value;
            AutomationProperties.SetName(this, value);
            InvalidateMeasure();
            InvalidateVisual();
        }
    }

    public ButtonKind Kind
    {
        get => _kind;
        set
        {
            if (_kind == value) return;
            _kind = value;
            InvalidateMeasure();
            InvalidateVisual();
        }
    }

    protected override Size MeasureOverride(Size availableSize)
    {
        var width = double.IsNaN(Width) ? Theme.Px(_text, _kind == ButtonKind.Danger) + 34 : Width;
        var height = double.IsNaN(Height) ? Theme.Row : Height;
        return new Size(width, height);
    }

    protected override void OnRender(DrawingContext dc)
    {
        var w = RenderSize.Width;
        var h = RenderSize.Height;
        var enabled = IsEnabled;
        var hover = enabled && (IsLaserOver || IsMouseOver);
        var down = enabled && _pressed && Inside(_point);
        Brush? fill = null;
        if (enabled)
        {
            if (_kind == ButtonKind.Danger) fill = Theme.Brush(Theme.Off);
            else if (down) fill = Theme.Brush(Theme.Line);
            else if (hover) fill = Theme.Brush(Theme.Tag);
        }
        if (fill is not null) dc.DrawRoundedRectangle(fill, null, new Rect(1, 1, w - 2, h - 2), 3, 3);
        var border = !enabled ? Theme.Hover : IsKeyboardFocused ? Theme.Text : Theme.Line;
        dc.DrawRoundedRectangle(null, Theme.Pen(border, 1), new Rect(0.5, 0.5, w - 1, h - 1), 4, 4);
        Theme.DrawText(dc, _text, new Rect(0, 0, w, h), HAlign.Center, VAlign.Center,
            enabled ? Theme.Text : Theme.TextDisabled, _kind == ButtonKind.Danger);
    }

    public override void Press(Point p)
    {
        if (!IsEnabled || !Inside(p)) return;
        _pressed = true;
        _point = p;
        InvalidateVisual();
    }

    public override void Drag(Point p)
    {
        if (!_pressed) return;
        _point = p;
        InvalidateVisual();
    }

    public override void Release(Point p)
    {
        if (!IsEnabled)
        {
            _pressed = false;
            return;
        }
        var click = _pressed && Inside(p);
        _pressed = false;
        InvalidateVisual();
        if (click) Clicked?.Invoke();
    }

    internal override bool HandleKey(Key key, bool repeat)
    {
        if (key != Key.Space || repeat) return false;
        Click();
        return true;
    }

    /// <summary>The same as a click: used by the keyboard and by the tests.</summary>
    internal void Click() => Clicked?.Invoke();
}

internal sealed class Slider : GuiControl
{
    private const double Knob = 28;
    private readonly int _min, _max;
    private int _value;
    private bool _pressed;

    public Slider(int min, int max)
    {
        _min = min;
        _max = max;
        _value = min;
    }

    public event Action<int>? ValueChanged;

    /// <summary>Fires once the value is final: on release, even outside, and on an arrow key.</summary>
    public event Action<int>? Committed;

    public int Minimum => _min;

    public int Maximum => _max;

    public int Value
    {
        get => _value;
        set
        {
            var v = Math.Clamp(value, _min, _max);
            if (v == _value) return;
            _value = v;
            InvalidateVisual();
            ValueChanged?.Invoke(v);
        }
    }

    protected override Size MeasureOverride(Size availableSize) => new(0, Theme.Row);

    private int ValueAt(double x)
    {
        var ratio = (x - Knob / 2) / Math.Max(1, RenderSize.Width - Knob);
        var clamped = Math.Clamp(ratio, 0, 1);
        return (int)Math.Round(_min + clamped * (_max - _min), MidpointRounding.ToEven);
    }

    protected override void OnRender(DrawingContext dc)
    {
        var w = RenderSize.Width;
        var h = RenderSize.Height;
        var enabled = IsEnabled;
        var lit = enabled && (IsLaserOver || IsMouseOver || IsKeyboardFocused || _pressed);
        var span = Math.Max(1, _max - _min);
        var x = Knob / 2 + (w - Knob) * (_value - _min) / span;
        var y = h / 2;
        if (lit) dc.DrawRoundedRectangle(Theme.Brush(Theme.Hover), null, new Rect(0, 0, w, h), 4, 4);
        var accent = enabled ? Theme.Accent : Theme.Line;
        var edge = enabled ? Theme.Edge : Theme.Line;
        dc.DrawRoundedRectangle(Theme.Brush(edge), null, new Rect(4, y - 3, w - 8, 6), 3, 3);
        dc.DrawRoundedRectangle(Theme.Brush(accent), null, new Rect(4, y - 3, x - 4, 6), 3, 3);
        dc.DrawEllipse(Theme.Brush(Theme.Card), lit ? Theme.Pen(Theme.Text, 2) : Theme.Pen(edge, 1), new Point(x, y),
            Knob / 2 - 1, Knob / 2 - 1);
        dc.DrawEllipse(Theme.Brush(accent), null, new Point(x, y), 8, 8);
    }

    public override void Press(Point p)
    {
        if (!IsEnabled || !Inside(p)) return;
        _pressed = true;
        Value = ValueAt(p.X);
        InvalidateVisual();
    }

    public override void Drag(Point p)
    {
        if (IsEnabled && _pressed) Value = ValueAt(p.X);
    }

    public override void Release(Point p)
    {
        if (!IsEnabled)
        {
            _pressed = false;
            return;
        }
        if (!_pressed) return;
        _pressed = false;
        InvalidateVisual();
        Committed?.Invoke(_value);
    }

    private void Step(int delta)
    {
        var before = _value;
        Value = _value + delta;
        if (_value != before) Committed?.Invoke(_value);
    }

    internal override bool HandleKey(Key key, bool repeat)
    {
        int? delta = key switch { Key.Left or Key.Down => -1, Key.Right or Key.Up => 1, _ => null };
        if (delta is not { } d) return false;
        Step(d);
        return true;
    }
}

internal sealed class Segments : GuiControl
{
    private readonly string[] _texts;
    private readonly bool _tab;
    private int _selected;
    private int _hoverIndex = -1;
    private int _pressedIndex = -1;

    public Segments(params string[] texts) : this(false, texts)
    {
    }

    /// <summary>tab: the page tabs, drawn as underlined text instead of a segment.</summary>
    public Segments(bool tab, params string[] texts)
    {
        _tab = tab;
        _texts = texts;
        UpdateName();
    }

    public event Action<int>? Chosen;

    public string[] Texts => _texts;

    public int SelectedIndex
    {
        get => _selected;
        set
        {
            var v = _texts.Length == 0 ? 0 : Math.Clamp(value, 0, _texts.Length - 1);
            if (_selected == v) return;
            _selected = v;
            UpdateName();
            InvalidateVisual();
        }
    }

    private void UpdateName()
    {
        AutomationProperties.SetName(this, _texts.Length == 0 ? "" : _texts[_selected]);
    }

    protected override Size MeasureOverride(Size availableSize) => new(0, Theme.Row);

    /// <summary>Cells split the width equally; the odd pixels go to the first and the last.</summary>
    private int[] CellWidths(double width)
    {
        var n = _texts.Length;
        var widths = new int[n];
        if (n == 0) return widths;
        var total = (int)Math.Round(width, MidpointRounding.ToEven);
        var each = total / n;
        var rest = total - each * n;
        for (var i = 0; i < n; i++) widths[i] = each;
        for (var k = 0; k < rest; k++)
        {
            var i = k % 2 == 0 ? k / 2 : n - 1 - k / 2;
            if (i < n) widths[i]++;
        }
        return widths;
    }

    private int CellAt(Point p)
    {
        if (p.X < 0 || p.Y < 0 || p.Y >= RenderSize.Height) return -1;
        var widths = CellWidths(RenderSize.Width);
        double x = 0;
        for (var i = 0; i < widths.Length; i++)
        {
            if (p.X >= x && p.X < x + widths[i]) return i;
            x += widths[i];
        }
        return -1;
    }

    protected override void OnRender(DrawingContext dc)
    {
        var w = RenderSize.Width;
        var h = RenderSize.Height;
        var enabled = IsEnabled;
        var widths = CellWidths(w);
        double x = 0;
        for (var i = 0; i < widths.Length; i++)
        {
            var r = new Rect(x, 0, widths[i], h);
            var selected = i == _selected;
            var hover = enabled && _hoverIndex == i && (IsLaserOver || IsMouseOver);
            if (_tab)
            {
                // Transparent, a 3 px bottom line that turns accent when checked, hover and focus fills.
                if (IsKeyboardFocused && selected) dc.DrawRectangle(Theme.Brush(Theme.Card), null, r);
                else if (hover) dc.DrawRectangle(Theme.Brush(Theme.Tag), null, r);
                dc.DrawRectangle(Theme.Brush(selected ? Theme.Accent : Theme.Line), null, new Rect(x, h - 3, widths[i], 3));
                Theme.DrawText(dc, _texts[i], r, HAlign.Center, VAlign.Center,
                    !enabled ? Theme.TextDisabled : selected ? Theme.Text : Theme.Text2, enabled && selected);
                x += widths[i];
                continue;
            }
            var tl = i == 0 ? 4 : 0;
            var bl = i == 0 ? 4 : 0;
            var tr = i == widths.Length - 1 ? 4 : 0;
            var br = i == widths.Length - 1 ? 4 : 0;
            var shape = Rounded(new Rect(x + 0.5, 0.5, widths[i] - 1, h - 1), tl, tr, br, bl);
            if (enabled && (selected || hover))
                dc.DrawGeometry(Theme.Brush(selected ? Theme.Selected : Theme.Tag), null, shape);
            var border = !enabled ? Theme.Line : IsKeyboardFocused && selected ? Theme.Text : Theme.Line;
            dc.DrawGeometry(null, Theme.Pen(border, 1), shape);
            Theme.DrawText(dc, _texts[i], r, HAlign.Center, VAlign.Center,
                !enabled ? Theme.TextDisabled : selected ? Theme.Text : Theme.Text2, enabled && selected);
            x += widths[i];
        }
    }

    private static StreamGeometry Rounded(Rect r, double tl, double tr, double br, double bl)
    {
        var g = new StreamGeometry();
        using (var c = g.Open())
        {
            c.BeginFigure(new Point(r.Left + tl, r.Top), true, true);
            c.LineTo(new Point(r.Right - tr, r.Top), true, false);
            if (tr > 0) c.ArcTo(new Point(r.Right, r.Top + tr), new Size(tr, tr), 0, false, SweepDirection.Clockwise, true, false);
            c.LineTo(new Point(r.Right, r.Bottom - br), true, false);
            if (br > 0) c.ArcTo(new Point(r.Right - br, r.Bottom), new Size(br, br), 0, false, SweepDirection.Clockwise, true, false);
            c.LineTo(new Point(r.Left + bl, r.Bottom), true, false);
            if (bl > 0) c.ArcTo(new Point(r.Left, r.Bottom - bl), new Size(bl, bl), 0, false, SweepDirection.Clockwise, true, false);
            c.LineTo(new Point(r.Left, r.Top + tl), true, false);
            if (tl > 0) c.ArcTo(new Point(r.Left + tl, r.Top), new Size(tl, tl), 0, false, SweepDirection.Clockwise, true, false);
        }
        g.Freeze();
        return g;
    }

    public override void Press(Point p)
    {
        if (!IsEnabled) return;
        var index = CellAt(p);
        if (index < 0) return;
        _pressedIndex = index;
        _hoverIndex = index;
        InvalidateVisual();
    }

    public override void Drag(Point p)
    {
        if (!IsEnabled) return;
        var index = CellAt(p);
        if (index != _hoverIndex)
        {
            _hoverIndex = index;
            InvalidateVisual();
        }
    }

    public override void Release(Point p)
    {
        if (!IsEnabled)
        {
            _pressedIndex = -1;
            InvalidateVisual();
            return;
        }
        var pressed = _pressedIndex;
        _pressedIndex = -1;
        if (pressed >= 0 && CellAt(p) == pressed) Chosen?.Invoke(pressed);
        InvalidateVisual();
    }

    private void Move(int delta)
    {
        var n = _texts.Length;
        if (n == 0) return;
        var next = (_selected + delta + n) % n;
        if (next != _selected) Chosen?.Invoke(next);
    }

    internal override bool HandleKey(Key key, bool repeat)
    {
        int? delta = key switch { Key.Left or Key.Up => -1, Key.Right or Key.Down => 1, _ => null };
        if (delta is not { } d) return false;
        Move(d);
        return true;
    }
}

/// <summary>Shows the chosen face camera; each click goes to the next one. One item cannot be changed.</summary>
internal sealed class CameraPicker : GuiControl
{
    private static readonly (string Name, string Id)[] Empty = [];
    private IReadOnlyList<(string Name, string Id)> _items = Empty;
    private int _selected;
    private bool _pressed;

    public CameraPicker()
    {
        AutomationProperties.SetName(this, T("フェイスカメラ"));
    }

    public event Action<int>? Activated;

    public IReadOnlyList<(string Name, string Id)> Items => _items;

    public int SelectedIndex
    {
        get => _selected;
        set
        {
            var v = _items.Count == 0 ? 0 : Math.Clamp(value, 0, _items.Count - 1);
            if (_selected == v) return;
            _selected = v;
            InvalidateVisual();
        }
    }

    public int IndexOf(string id)
    {
        for (var i = 0; i < _items.Count; i++)
            if (_items[i].Id == id) return i;
        return -1;
    }

    public void SetItems(IReadOnlyList<(string Name, string Id)> items, int selected)
    {
        _items = items;
        var v = items.Count == 0 ? 0 : Math.Clamp(selected, 0, items.Count - 1);
        _selected = v;
        IsEnabled = items.Count > 1;
        InvalidateMeasure();
        InvalidateVisual();
    }

    protected override Size MeasureOverride(Size availableSize) => new(0, Theme.Row);

    protected override void OnRender(DrawingContext dc)
    {
        var w = RenderSize.Width;
        var h = RenderSize.Height;
        var enabled = IsEnabled;
        var hover = enabled && (IsLaserOver || IsMouseOver);
        if (hover || _pressed)
            dc.DrawRoundedRectangle(Theme.Brush(_pressed ? Theme.Line : Theme.Tag), null, new Rect(1, 1, w - 2, h - 2), 3, 3);
        var border = !enabled ? Theme.Hover : IsKeyboardFocused ? Theme.Text : Theme.Line;
        dc.DrawRoundedRectangle(null, Theme.Pen(border, 1), new Rect(0.5, 0.5, w - 1, h - 1), 4, 4);
        var counter = _items.Count > 1 ? $"{_selected + 1}/{_items.Count}  ›" : "";
        var counterWidth = Theme.Px(counter);
        var reserved = counter.Length > 0 ? counterWidth + 8 : 0;
        var name = _items.Count > 0 ? _items[_selected].Name : "";
        var left = 17.0;
        var room = Math.Max(0, w - left - 16 - reserved);
        Theme.DrawText(dc, name, new Rect(left, 0, room, h), HAlign.Left, VAlign.Center,
            enabled ? Theme.Text : Theme.TextDisabled, maxWidth: room);
        if (counter.Length > 0)
            Theme.DrawText(dc, counter, new Rect(0, 0, w - 16, h), HAlign.Right, VAlign.Center, Theme.Text2);
    }

    private void Next()
    {
        if (_items.Count <= 1) return;
        _selected = (_selected + 1) % _items.Count;
        InvalidateVisual();
        Activated?.Invoke(_selected);
    }

    public override void Press(Point p)
    {
        if (!IsEnabled || !Inside(p)) return;
        _pressed = true;
        InvalidateVisual();
    }

    public override void Drag(Point p)
    {
    }

    public override void Release(Point p)
    {
        if (!IsEnabled)
        {
            _pressed = false;
            return;
        }
        var click = _pressed && Inside(p);
        _pressed = false;
        InvalidateVisual();
        if (click) Next();
    }

    private void Move(int delta)
    {
        if (!IsEnabled || _items.Count <= 1) return;
        _selected = (_selected + delta + _items.Count) % _items.Count;
        InvalidateVisual();
        Activated?.Invoke(_selected);
    }

    internal override bool HandleKey(Key key, bool repeat)
    {
        int? delta = key switch { Key.Left or Key.Up => -1, Key.Right or Key.Down => 1, _ => null };
        if (delta is not { } d) return false;
        Move(d);
        return true;
    }
}
