using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Layout;
using ParquetNeo.Gui.Data;

namespace ParquetNeo.Gui.Controls;

/// <summary>The grid, with a scroll bar at the right for the rows and one at the bottom for the columns.</summary>
internal sealed class ParquetGridView : Grid
{
    private readonly ScrollBar _vertical = new() { Orientation = Orientation.Vertical, AllowAutoHide = false, Minimum = 0 };
    private readonly ScrollBar _horizontal = new() { Orientation = Orientation.Horizontal, AllowAutoHide = false, Minimum = 0 };
    private bool _updating;

    public ParquetGridView()
    {
        Canvas = new ParquetGrid();
        RowDefinitions = [new RowDefinition(GridLength.Star), new RowDefinition(GridLength.Auto)];
        ColumnDefinitions = [new ColumnDefinition(GridLength.Star), new ColumnDefinition(GridLength.Auto)];

        SetRow(Canvas, 0);
        SetColumn(Canvas, 0);
        SetRow(_vertical, 0);
        SetColumn(_vertical, 1);
        SetRow(_horizontal, 1);
        SetColumn(_horizontal, 0);

        // The scroll bars are over the grid and below its header and the numbers of its rows, so that they are where the rows are.
        _vertical.Margin = new Thickness(0, ParquetGrid.HeaderHeight, 0, 0);
        Children.Add(Canvas);
        Children.Add(_vertical);
        Children.Add(_horizontal);

        Canvas.ViewChanged += UpdateScrollBars;
        _vertical.ValueChanged += (_, _) => Scrolled();
        _horizontal.ValueChanged += (_, _) => Scrolled();
    }

    public ParquetGrid Canvas { get; }

    public ParquetDocument? Document
    {
        get => Canvas.Document;
        set => Canvas.Document = value;
    }

    private void Scrolled()
    {
        if (!_updating)
        {
            Canvas.ScrollTo(_horizontal.Value, _vertical.Value);
        }
    }

    private void UpdateScrollBars()
    {
        _updating = true;
        try
        {
            _horizontal.Margin = new Thickness(Canvas.GutterWidth, 0, 0, 0);
            Update(_vertical, Canvas.ExtentHeight, Canvas.ViewportHeight, Canvas.VerticalOffset, ParquetGrid.RowHeight);
            Update(_horizontal, Canvas.ExtentWidth, Canvas.ViewportWidth, Canvas.HorizontalOffset, 40);
        }
        finally
        {
            _updating = false;
        }
    }

    private static void Update(ScrollBar bar, double extent, double viewport, double offset, double small)
    {
        double max = Math.Max(0, extent - viewport);
        bar.Maximum = max;
        bar.ViewportSize = viewport;
        bar.SmallChange = small;
        bar.LargeChange = Math.Max(small, viewport * 0.9);
        bar.Value = Math.Clamp(offset, 0, max);
        bar.IsVisible = max > 0;
    }
}
