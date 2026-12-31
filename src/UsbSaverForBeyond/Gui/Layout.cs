using System.Windows;
using System.Windows.Controls;

namespace UsbSaverForBeyond;

/// <summary>A stretch or a fixed gap in a row or a column.</summary>
internal sealed class Spacer : FrameworkElement
{
    public Spacer(bool stretch = true, double size = 0)
    {
        Stretch = stretch;
        Size = size;
    }

    public bool Stretch { get; }

    public double Size { get; }

    protected override Size MeasureOverride(Size availableSize) => new(0, 0);
}

/// <summary>Horizontal layout. Spacing goes between the items; a stretch takes what is left.</summary>
internal sealed class Row : Panel
{
    public double Spacing { get; set; } = 8;

    private static bool IsStretch(UIElement child) => child is Spacer { Stretch: true } or Slider or CameraPicker;

    protected override Size MeasureOverride(Size availableSize)
    {
        double width = 0, height = 0;
        var first = true;
        foreach (UIElement child in Children)
        {
            if (child.Visibility != Visibility.Visible) continue;
            if (!first && child is not Spacer) width += Spacing;
            if (child is Spacer spacer)
            {
                if (!spacer.Stretch) width += spacer.Size;
                first = false;
                continue;
            }
            child.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
            if (!IsStretch(child)) width += child.DesiredSize.Width;
            height = Math.Max(height, child.DesiredSize.Height);
            first = false;
        }
        return new Size(width, Math.Max(Theme.Row, height));
    }

    protected override Size ArrangeOverride(Size finalSize)
    {
        double fixedWidth = 0;
        var stretches = 0;
        var first = true;
        foreach (UIElement child in Children)
        {
            if (child.Visibility != Visibility.Visible) continue;
            if (!first && child is not Spacer) fixedWidth += Spacing;
            if (child is Spacer spacer)
            {
                if (spacer.Stretch) stretches++;
                else fixedWidth += spacer.Size;
            }
            else if (IsStretch(child)) stretches++;
            else fixedWidth += child.DesiredSize.Width;
            first = false;
        }
        // A label on its own (a card title) fills the row.
        var expand = stretches == 0
            ? Children.OfType<TextLabel>().Where(l =>
                l.Visibility == Visibility.Visible && l.Role != LabelStyle.Tag && double.IsNaN(l.Width)).ToList()
            : [];
        var extra = Distribute(Math.Max(0, finalSize.Width - fixedWidth), Math.Max(stretches, expand.Count));
        if (expand.Count > 0)
        {
            var share = Math.Max(0, finalSize.Width - fixedWidth) / expand.Count;
            for (var i = 0; i < expand.Count; i++) extra[i] = share;
        }
        double x = 0;
        var k = 0;
        first = true;
        foreach (UIElement child in Children)
        {
            if (child.Visibility != Visibility.Visible) continue;
            if (!first && child is not Spacer) x += Spacing;
            double width;
            if (child is Spacer spacer)
            {
                width = spacer.Stretch ? extra[k++] : spacer.Size;
            }
            else if (IsStretch(child))
            {
                width = extra[k++];
            }
            else
            {
                var index = child is TextLabel label ? expand.IndexOf(label) : -1;
                width = index >= 0 ? extra[index] : child.DesiredSize.Width;
            }
            if (child is not Spacer)
            {
                var height = child is TextLabel { Role: not LabelStyle.Tag } ? finalSize.Height
                    : Math.Min(child.DesiredSize.Height, finalSize.Height);
                ((FrameworkElement)child).Arrange(new Rect(x, (finalSize.Height - height) / 2, width, height));
            }
            x += width;
            first = false;
        }
        return finalSize;
    }

    /// <summary>Splits the spare space equally; the odd pixels go to the first and the last items.</summary>
    internal static double[] Distribute(double space, int count)
    {
        var sizes = new double[count];
        if (count == 0) return sizes;
        var total = (int)Math.Round(space, MidpointRounding.ToEven);
        if (total <= 0) return sizes;
        var each = total / count;
        var rest = total - each * count;
        for (var i = 0; i < count; i++) sizes[i] = each;
        for (var k = 0; k < rest; k++)
        {
            var i = k % 2 == 0 ? k / 2 : count - 1 - k / 2;
            if (i < count) sizes[i]++;
        }
        return sizes;
    }
}

/// <summary>Vertical layout, with the same rules as Row.</summary>
internal sealed class Column : Panel
{
    public double Spacing { get; set; } = 12;

    private static bool IsStretch(UIElement child) => child is Spacer { Stretch: true } or Pages;

    protected override Size MeasureOverride(Size availableSize)
    {
        double height = 0, width = 0;
        var first = true;
        foreach (UIElement child in Children)
        {
            if (child.Visibility != Visibility.Visible) continue;
            if (!first && child is not Spacer) height += Spacing;
            if (child is Spacer spacer)
            {
                if (!spacer.Stretch) height += spacer.Size;
                first = false;
                continue;
            }
            child.Measure(new Size(availableSize.Width, double.PositiveInfinity));
            height += child.DesiredSize.Height;
            width = Math.Max(width, child.DesiredSize.Width);
            first = false;
        }
        return new Size(width, height);
    }

    protected override Size ArrangeOverride(Size finalSize)
    {
        double fixedHeight = 0;
        var stretches = 0;
        var first = true;
        foreach (UIElement child in Children)
        {
            if (child.Visibility != Visibility.Visible) continue;
            if (!first && child is not Spacer) fixedHeight += Spacing;
            if (child is Spacer spacer)
            {
                if (spacer.Stretch) stretches++;
                else fixedHeight += spacer.Size;
            }
            else if (IsStretch(child)) stretches++;
            else fixedHeight += child.DesiredSize.Height;
            first = false;
        }
        var extra = Row.Distribute(Math.Max(0, finalSize.Height - fixedHeight), stretches);
        double y = 0;
        var k = 0;
        first = true;
        foreach (UIElement child in Children)
        {
            if (child.Visibility != Visibility.Visible) continue;
            if (!first && child is not Spacer) y += Spacing;
            if (child is Spacer spacer)
            {
                y += spacer.Stretch ? extra[k++] : spacer.Size;
                first = false;
                continue;
            }
            var height = IsStretch(child) ? extra[k++] : child.DesiredSize.Height;
            ((FrameworkElement)child).Arrange(new Rect(0, y, finalSize.Width, height));
            y += height;
            first = false;
        }
        return finalSize;
    }
}

internal sealed class Card : Border
{
    public Card(UIElement child)
    {
        Child = child;
        Background = Theme.Brush(Theme.Card);
        CornerRadius = new CornerRadius(8);
        Padding = new Thickness(24, 12, 24, 12);
    }
}

/// <summary>The two right-hand pages; the one not shown is collapsed, so the laser cannot touch it.</summary>
internal sealed class Pages : Panel
{
    private int _current;

    public Pages(Column automatic, Column app)
    {
        Children.Add(automatic);
        Children.Add(app);
        app.Visibility = Visibility.Collapsed;
    }

    public int CurrentIndex
    {
        get => _current;
        set
        {
            if (_current == value) return;
            _current = value;
            for (var i = 0; i < Children.Count; i++)
                Children[i].Visibility = i == _current ? Visibility.Visible : Visibility.Collapsed;
            InvalidateMeasure();
        }
    }

    protected override Size MeasureOverride(Size availableSize)
    {
        var page = (UIElement)Children[_current];
        page.Measure(availableSize);
        return page.DesiredSize;
    }

    protected override Size ArrangeOverride(Size finalSize)
    {
        ((UIElement)Children[_current]).Arrange(new Rect(0, 0, finalSize.Width, finalSize.Height));
        return finalSize;
    }
}

/// <summary>The four readouts of the temperature card.</summary>
internal sealed class Readouts : Panel
{
    private const double Gap = 12, SpacerColumn = 16, LastColumn = 88, RowGap = 4;
    private readonly List<Item> _items = [];

    private sealed record Item(TextLabel Element, int Row, int Column, int Span, bool Right);

    public void Add(TextLabel label, int row, int column, int span = 1, bool right = false)
    {
        _items.Add(new Item(label, row, column, span, right));
        Children.Add(label);
    }

    private (double[] Columns, double[] Rows) Sizes(double width)
    {
        var columns = new double[5];
        foreach (var item in _items)
        {
            var w = item.Element.DesiredSize.Width;
            if (item.Column == 0 && item.Span == 1) columns[0] = Math.Max(columns[0], w);
            else if (item.Column == 3) columns[3] = Math.Max(columns[3], w);
            else if (item.Column == 1) columns[1] = Math.Max(columns[1], w);
        }
        // The label on the last row spans the first two columns.
        foreach (var item in _items)
            if (item.Column == 0 && item.Span == 2)
                columns[1] = Math.Max(columns[1], item.Element.DesiredSize.Width - Gap - columns[0]);
        columns[2] = SpacerColumn;
        columns[4] = LastColumn;
        columns[1] = Math.Max(columns[1], width - columns[0] - columns[3] - SpacerColumn - LastColumn - 4 * Gap);
        var rows = new double[_items.Count == 0 ? 0 : _items.Max(i => i.Row) + 1];
        foreach (var item in _items)
            rows[item.Row] = Math.Max(rows[item.Row], item.Element.DesiredSize.Height);
        return (columns, rows);
    }

    private static double Start(double[] columns, int column)
    {
        double x = 0;
        for (var c = 0; c < column; c++) x += columns[c] + Gap;
        return x;
    }

    protected override Size MeasureOverride(Size availableSize)
    {
        foreach (var item in _items) item.Element.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
        var width = double.IsInfinity(availableSize.Width) || double.IsNaN(availableSize.Width)
            ? _items.Sum(i => i.Element.DesiredSize.Width + Gap * i.Span)
            : availableSize.Width;
        var (columns, rows) = Sizes(width);
        var total = rows.Sum() + RowGap * Math.Max(0, rows.Length - 1);
        return new Size(columns.Sum() + 4 * Gap, total);
    }

    protected override Size ArrangeOverride(Size finalSize)
    {
        var (columns, rows) = Sizes(finalSize.Width);
        var rowY = new double[rows.Length];
        double y = 0;
        for (var r = 0; r < rows.Length; r++)
        {
            rowY[r] = y;
            y += rows[r] + RowGap;
        }
        foreach (var item in _items)
        {
            var x = Start(columns, item.Column);
            var spanWidth = 0.0;
            for (var c = item.Column; c < item.Column + item.Span; c++) spanWidth += columns[c] + (c > item.Column ? Gap : 0);
            var elementWidth = item.Element.DesiredSize.Width;
            item.Element.Arrange(new Rect(item.Right ? x + spanWidth - elementWidth : x, rowY[item.Row], elementWidth,
                item.Element.DesiredSize.Height));
        }
        return finalSize;
    }
}
