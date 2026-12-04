using System.Globalization;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Input.Platform;
using Avalonia.Media;
using Avalonia.Threading;
using ParquetNeo.Gui.Data;

namespace ParquetNeo.Gui.Controls;

/// <summary>
/// A grid that draws only the rows and the columns that are on the screen, from the compact values of <see cref="ParquetDocument"/>: no
/// object is made for a cell that is not drawn, so a file of any number of rows takes the memory of a screen. The top of it is a header
/// for each column with its name, its type and what the footer of the file says about it, which stays in place while the rows scroll.
/// </summary>
internal sealed class ParquetGrid : Control
{
    public const double RowHeight = 24;
    public const double HeaderHeight = 124;
    private const double MinColumnWidth = 48;
    private const double CellPadding = 8;
    private const double ResizeHandle = 4;
    private const int SortMarkWidth = 16;
    private const int TextCacheLimit = 6000;

    private static readonly CultureInfo Culture = CultureInfo.InvariantCulture;
    private static readonly Typeface Regular = new(FontFamily.Default);
    private static readonly Typeface Bold = new(FontFamily.Default, FontStyle.Normal, FontWeight.SemiBold);
    private static readonly Typeface Italic = new(FontFamily.Default, FontStyle.Italic);

    private readonly Dictionary<(string Text, int Style, int Width), FormattedText> _texts = [];
    private ParquetDocument? _document;
    private double[] _widths = [];
    private double[] _starts = [0];
    private double _horizontalOffset;
    private double _verticalOffset;
    private int _scrollDirection = 1;
    private int _resizing = -1;
    private double _resizeFrom;
    private double _resizeWidth;
    private bool _redrawPending;
    private IReadOnlySet<int> _filteredColumns = new HashSet<int>();
    private int _pressedHeader = -1;

    public ParquetGrid()
    {
        Focusable = true;
        ClipToBounds = true;
        ActualThemeVariantChanged += (_, _) =>
        {
            _texts.Clear();
            InvalidateVisual();
        };
    }

    /// <summary>Raised when what is shown moved or changed size, so that the scroll bars can follow.</summary>
    public event Action? ViewChanged;

    /// <summary>Raised when another cell is selected.</summary>
    public event Action? SelectionChanged;

    /// <summary>Raised when a person asks, from the menu of a header or of a cell, for the rows to be filtered by a column.</summary>
    public event Action<FilterCondition>? FilterRequested;

    /// <summary>Raised when a person asks, by clicking a header or from its menu, for the rows to be ordered by a column (or, with <c>null</c>, to be as they are in the file).</summary>
    public event Action<SortSpec?>? SortRequested;

    /// <summary>The columns that the rows are filtered by: their header is marked.</summary>
    public IReadOnlySet<int> FilteredColumns
    {
        get => _filteredColumns;
        set
        {
            _filteredColumns = value;
            InvalidateVisual();
        }
    }

    public long SelectedRow { get; private set; } = -1;

    public int SelectedColumn { get; private set; } = -1;

    public ParquetDocument? Document
    {
        get => _document;
        set
        {
            if (_document is not null)
            {
                _document.Changed -= OnDocumentChanged;
                _document.RowsChanged -= OnRowsChanged;
            }

            _document = value;
            _texts.Clear();
            _horizontalOffset = 0;
            _verticalOffset = 0;
            SelectedRow = -1;
            SelectedColumn = -1;
            _widths = value is null ? [] : value.Columns.Select(c => c.DefaultWidth).ToArray();
            RebuildStarts();
            _filteredColumns = new HashSet<int>();
            if (value is not null)
            {
                value.Changed += OnDocumentChanged;
                value.RowsChanged += OnRowsChanged;
            }

            ViewChanged?.Invoke();
            SelectionChanged?.Invoke();
            InvalidateVisual();
        }
    }

    /// <summary>The width of the numbers of the rows, at the left, which do not scroll sideways.</summary>
    public double GutterWidth => _document is null ? 0 : Math.Max(64, (_document.TotalRows.ToString(Culture).Length * 8) + 24);

    public double ExtentWidth => _starts[^1];

    public double ExtentHeight => (_document?.RowCount ?? 0) * RowHeight;

    public double ViewportWidth => Math.Max(0, Bounds.Width - GutterWidth);

    public double ViewportHeight => Math.Max(0, Bounds.Height - HeaderHeight);

    public double HorizontalOffset => _horizontalOffset;

    public double VerticalOffset => _verticalOffset;

    /// <summary>Scrolls to an offset, in pixels from the start of the columns and of the rows.</summary>
    public void ScrollTo(double horizontal, double vertical)
    {
        double h = Math.Clamp(horizontal, 0, Math.Max(0, ExtentWidth - ViewportWidth));
        double v = Math.Clamp(vertical, 0, Math.Max(0, ExtentHeight - ViewportHeight));
        bool sameHorizontal = Math.Abs(h - _horizontalOffset) < 0.01;
        bool sameVertical = Math.Abs(v - _verticalOffset) < 0.01;
        if (sameHorizontal && sameVertical)
        {
            return;
        }

        if (!sameVertical)
        {
            _scrollDirection = v > _verticalOffset ? 1 : -1;
        }

        _horizontalOffset = h;
        _verticalOffset = v;
        ViewChanged?.Invoke();
        InvalidateVisual();
    }

    /// <summary>Scrolls so that a row is the first one shown, and selects it.</summary>
    public void GoToRow(long row)
    {
        if (_document is null || _document.RowCount == 0)
        {
            return;
        }

        row = Math.Clamp(row, 0, _document.RowCount - 1);
        Select(row, Math.Max(SelectedColumn, 0));
        ScrollTo(_horizontalOffset, row * RowHeight);
    }

    protected override Size MeasureOverride(Size availableSize) => new(
        double.IsInfinity(availableSize.Width) ? 400 : availableSize.Width,
        double.IsInfinity(availableSize.Height) ? 300 : availableSize.Height);

    protected override void OnSizeChanged(SizeChangedEventArgs e)
    {
        base.OnSizeChanged(e);
        ScrollTo(_horizontalOffset, _verticalOffset);
        ViewChanged?.Invoke();
    }

    public override void Render(DrawingContext context)
    {
        var palette = GridPalette.For(ActualThemeVariant);
        var size = Bounds.Size;
        context.DrawRectangle(palette.Background, null, new Rect(size));
        var document = _document;
        if (document is null)
        {
            return;
        }

        double gutter = GutterWidth;
        double bodyHeight = Math.Max(0, size.Height - HeaderHeight);
        long firstRow = (long)Math.Floor(_verticalOffset / RowHeight);
        long lastRow = Math.Min(document.RowCount - 1, (long)Math.Floor((_verticalOffset + bodyHeight) / RowHeight));
        int firstColumn = ColumnAt(_horizontalOffset);
        int lastColumn = ColumnAt(_horizontalOffset + Math.Max(0, size.Width - gutter));
        document.Request(firstRow, lastRow, firstColumn, lastColumn, _scrollDirection);

        if (_texts.Count > TextCacheLimit)
        {
            _texts.Clear();
        }

        DrawBody(context, palette, document, gutter, bodyHeight, firstRow, lastRow, firstColumn, lastColumn);
        DrawHeader(context, palette, document, gutter, size.Width, firstColumn, lastColumn);
        if (document.IsFiltered && document.RowCount == 0)
        {
            var progress = document.Progress;
            string message = progress.Active ? "Looking for rows…" : "No row holds the filters.";
            if (progress.Error is not null)
            {
                message = "The filter could not be applied: " + progress.Error;
            }

            var notice = Text(message, 1, (int)Math.Max(1, size.Width - gutter - 40));
            notice.SetForegroundBrush(palette.Muted);
            context.DrawText(notice, new Point(gutter + 20, HeaderHeight + 20));
        }
    }

    private void DrawBody(DrawingContext context, GridPalette palette, ParquetDocument document, double gutter, double bodyHeight, long firstRow, long lastRow, int firstColumn, int lastColumn)
    {
        double width = Bounds.Width;
        double rowTop = HeaderHeight - (_verticalOffset - (firstRow * RowHeight));
        using (context.PushClip(new Rect(0, HeaderHeight, width, bodyHeight)))
        {
            for (long row = firstRow; row <= lastRow; row++, rowTop += RowHeight)
            {
                var band = new Rect(0, rowTop, width, RowHeight);
                if (row == SelectedRow)
                {
                    context.DrawRectangle(palette.SelectedRow, null, band);
                }
                else if ((row & 1) == 1)
                {
                    context.DrawRectangle(palette.Alternate, null, band);
                }

                context.DrawLine(palette.GridLine, new Point(0, rowTop + RowHeight), new Point(width, rowTop + RowHeight));
            }

            using (context.PushClip(new Rect(gutter, HeaderHeight, Math.Max(0, width - gutter), bodyHeight)))
            {
                DrawCells(context, palette, document, gutter, firstRow, lastRow, firstColumn, lastColumn);
            }

            // The numbers of the rows stay at the left.
            context.DrawRectangle(palette.Header, null, new Rect(0, HeaderHeight, gutter, bodyHeight));
            rowTop = HeaderHeight - (_verticalOffset - (firstRow * RowHeight));
            for (long row = firstRow; row <= lastRow; row++, rowTop += RowHeight)
            {
                // The number of a row is its place in the file, whatever the filter shows.
                var number = Text((document.FileRow(row) + 1).ToString("N0", Culture), 0, (int)(gutter - 12));
                number.TextAlignment = TextAlignment.Right;
                number.SetForegroundBrush(palette.Muted);
                context.DrawText(number, new Point(6, rowTop + ((RowHeight - number.Height) / 2)));
            }

            context.DrawLine(palette.Line, new Point(gutter, HeaderHeight), new Point(gutter, HeaderHeight + bodyHeight));
        }
    }

    private void DrawCells(DrawingContext context, GridPalette palette, ParquetDocument document, double gutter, long firstRow, long lastRow, int firstColumn, int lastColumn)
    {
        for (int column = firstColumn; column <= lastColumn && column < _widths.Length; column++)
        {
            double left = gutter + _starts[column] - _horizontalOffset;
            double width = _widths[column];
            double rowTop = HeaderHeight - (_verticalOffset - (firstRow * RowHeight));
            bool numeric = document.Columns[column].IsNumeric;
            for (long row = firstRow; row <= lastRow; row++, rowTop += RowHeight)
            {
                var cell = document.Cell(row, column);
                DrawCell(context, palette, cell, left, rowTop, width, numeric);
                if (row == SelectedRow && column == SelectedColumn)
                {
                    context.DrawRectangle(null, palette.AccentPen, new Rect(left + 1, rowTop + 1, width - 2, RowHeight - 2));
                }
            }

            context.DrawLine(palette.GridLine, new Point(left + width, HeaderHeight), new Point(left + width, Bounds.Height));
        }
    }

    private void DrawCell(DrawingContext context, GridPalette palette, Cell cell, double left, double top, double width, bool numeric)
    {
        int textWidth = (int)Math.Max(1, width - (2 * CellPadding));
        FormattedText text;
        switch (cell.State)
        {
            case CellState.Value:
                text = Text(cell.Text!, 0, textWidth);
                text.SetForegroundBrush(palette.Text);
                text.TextAlignment = numeric ? TextAlignment.Right : TextAlignment.Left;
                break;
            case CellState.Null:
                text = Text("null", 1, textWidth);
                text.SetForegroundBrush(palette.Muted);
                text.TextAlignment = numeric ? TextAlignment.Right : TextAlignment.Left;
                break;
            case CellState.Error:
                text = Text(cell.Text ?? "error", 0, textWidth);
                text.SetForegroundBrush(palette.Error);
                text.TextAlignment = TextAlignment.Left;
                break;
            case CellState.Loading:
                // What is not read yet is a bar, so that the grid does not jump when it arrives.
                context.DrawRectangle(palette.Placeholder, null, new Rect(left + CellPadding, top + 7, Math.Min(width - (2 * CellPadding), 56), RowHeight - 14), 3, 3);
                return;
            default:
                return;
        }

        context.DrawText(text, new Point(left + CellPadding, top + ((RowHeight - text.Height) / 2)));
    }

    private void DrawHeader(DrawingContext context, GridPalette palette, ParquetDocument document, double gutter, double width, int firstColumn, int lastColumn)
    {
        context.DrawRectangle(palette.Header, null, new Rect(0, 0, width, HeaderHeight));
        using (context.PushClip(new Rect(gutter, 0, Math.Max(0, width - gutter), HeaderHeight)))
        {
            for (int column = firstColumn; column <= lastColumn && column < _widths.Length; column++)
            {
                double left = gutter + _starts[column] - _horizontalOffset;
                DrawColumnHeader(context, palette, document, document.Columns[column], left, _widths[column]);
            }
        }

        // The corner has what the file as a whole is.
        var corner = Text(Humanize.Count(document.RowCount), 1, (int)gutter - 8);
        corner.SetForegroundBrush(palette.Muted);
        context.DrawRectangle(palette.Header, null, new Rect(0, 0, gutter, HeaderHeight));
        context.DrawText(corner, new Point(4, HeaderHeight - corner.Height - 6));
        context.DrawLine(palette.Line, new Point(0, HeaderHeight), new Point(width, HeaderHeight));
        context.DrawLine(palette.Line, new Point(gutter, 0), new Point(gutter, HeaderHeight));
    }

    private void DrawColumnHeader(DrawingContext context, GridPalette palette, ParquetDocument document, ColumnDescription column, double left, double width)
    {
        int textWidth = (int)Math.Max(1, width - (2 * CellPadding));
        double x = left + CellPadding;
        double y = 6;

        bool sorted = document.Sort is { } sort && sort.Column == column.Index;
        var name = Text(column.Name, 2, sorted ? Math.Max(1, textWidth - SortMarkWidth) : textWidth);
        name.SetForegroundBrush(palette.Text);
        context.DrawText(name, new Point(x, y));
        if (sorted)
        {
            var mark = Text(document.Sort!.Value.Descending ? "▼" : "▲", 2, SortMarkWidth);
            mark.SetForegroundBrush(palette.Accent);
            context.DrawText(mark, new Point(left + width - CellPadding - SortMarkWidth + 4, y));
        }

        y += 20;

        string shape = column.IsRepeated ? " · list" : string.Empty;
        var type = Text(column.TypeText + shape, 3, textWidth);
        type.SetForegroundBrush(palette.Accent);
        context.DrawText(type, new Point(x, y));
        y += 22;

        var stats = document.StatsOf(column.Index);
        string[] labels = ["nulls", "min", "max", "size"];
        string[] values = stats is null ? ["…", "…", "…", "…"] : Describe(stats);
        for (int line = 0; line < labels.Length; line++)
        {
            var label = Text(labels[line], 3, 38);
            label.SetForegroundBrush(palette.Muted);
            context.DrawText(label, new Point(x, y));
            var value = Text(values[line], 4, Math.Max(1, textWidth - 40));
            value.SetForegroundBrush(palette.Text);
            context.DrawText(value, new Point(x + 40, y));
            y += 18;
        }

        if (_filteredColumns.Contains(column.Index))
        {
            context.DrawRectangle(palette.Accent, null, new Rect(left, 0, width, 3));
        }

        context.DrawLine(palette.Line, new Point(left + width, 0), new Point(left + width, HeaderHeight));
    }

    /// <summary>The lines of statistics of a column: how many nulls, the smallest and the largest value, and the size.</summary>
    internal static string[] Describe(ColumnStats stats)
    {
        string nulls = "—";
        if (stats.NullCount is { } count)
        {
            nulls = stats.Entries > 0 ? $"{Humanize.Count(count)}  ({count * 100.0 / stats.Entries:0.##}%)" : Humanize.Count(count);
        }

        string size = Humanize.Bytes(stats.CompressedBytes);
        if (stats.Codecs.Length > 0)
        {
            size += " · " + stats.Codecs;
        }

        if (stats.Encodings.Length > 0)
        {
            size += " · " + stats.Encodings;
        }

        return [nulls, stats.Min ?? "—", stats.Max ?? "—", size];
    }

    /// <summary>A text for the screen, kept for the next frames: the same cells are drawn again at every frame while the grid is still.</summary>
    private FormattedText Text(string text, int style, int width)
    {
        var key = (text, style, width);
        if (!_texts.TryGetValue(key, out var formatted))
        {
            var typeface = style switch
            {
                1 => Italic,
                2 => Bold,
                _ => Regular,
            };
            double emSize = style >= 3 ? 11 : 13;
            formatted = new FormattedText(text, Culture, FlowDirection.LeftToRight, typeface, emSize, Brushes.Black)
            {
                MaxTextWidth = width,
                MaxTextHeight = 20,
                Trimming = TextTrimming.CharacterEllipsis,
            };
            _texts[key] = formatted;
        }

        return formatted;
    }

    private void RebuildStarts()
    {
        _starts = new double[_widths.Length + 1];
        for (int i = 0; i < _widths.Length; i++)
        {
            _starts[i + 1] = _starts[i] + _widths[i];
        }
    }

    /// <summary>The column that is at a distance from the first one, in pixels.</summary>
    private int ColumnAt(double offset)
    {
        if (_widths.Length == 0)
        {
            return 0;
        }

        int index = Array.BinarySearch(_starts, offset);
        int column = index >= 0 ? index : ~index - 1;
        return Math.Clamp(column, 0, _widths.Length - 1);
    }

    /// <summary>The rows shown are other ones: the grid follows, and a selection that is no longer there goes.</summary>
    private void OnRowsChanged() =>
        Dispatcher.UIThread.Post(
            () =>
            {
                if (_document is null)
                {
                    return;
                }

                if (SelectedRow >= _document.RowCount)
                {
                    SelectedRow = -1;
                    SelectedColumn = -1;
                    SelectionChanged?.Invoke();
                }

                ScrollTo(_horizontalOffset, _verticalOffset);
                ViewChanged?.Invoke();
                InvalidateVisual();
            },
            DispatcherPriority.Background);

    /// <summary>Goes back to the first row, with nothing selected: for when what the grid shows is not the rows it showed.</summary>
    public void ResetRows()
    {
        _verticalOffset = 0;
        SelectedRow = -1;
        SelectedColumn = -1;
        ViewChanged?.Invoke();
        SelectionChanged?.Invoke();
        InvalidateVisual();
    }

    private void OnDocumentChanged()
    {
        if (_redrawPending)
        {
            return;
        }

        _redrawPending = true;
        Dispatcher.UIThread.Post(
            () =>
            {
                _redrawPending = false;
                InvalidateVisual();
            },
            DispatcherPriority.Background);
    }

    private void Select(long row, int column)
    {
        if (_document is null || _document.RowCount == 0)
        {
            return;
        }

        row = Math.Clamp(row, 0, _document.RowCount - 1);
        column = Math.Clamp(column, 0, Math.Max(0, _widths.Length - 1));
        if (row == SelectedRow && column == SelectedColumn)
        {
            return;
        }

        SelectedRow = row;
        SelectedColumn = column;
        EnsureVisible(row, column);
        SelectionChanged?.Invoke();
        InvalidateVisual();
    }

    private void EnsureVisible(long row, int column)
    {
        double top = row * RowHeight;
        double vertical = _verticalOffset;
        if (top < vertical)
        {
            vertical = top;
        }
        else if (top + RowHeight > vertical + ViewportHeight)
        {
            vertical = top + RowHeight - ViewportHeight;
        }

        double horizontal = _horizontalOffset;
        double left = _starts[column];
        if (left < horizontal)
        {
            horizontal = left;
        }
        else if (left + _widths[column] > horizontal + ViewportWidth)
        {
            horizontal = left + _widths[column] - ViewportWidth;
        }

        ScrollTo(horizontal, vertical);
    }

    protected override void OnPointerWheelChanged(PointerWheelEventArgs e)
    {
        base.OnPointerWheelChanged(e);
        double step = RowHeight * 3;
        if ((e.KeyModifiers & KeyModifiers.Shift) != 0)
        {
            ScrollTo(_horizontalOffset - (e.Delta.Y * 60), _verticalOffset);
        }
        else
        {
            ScrollTo(_horizontalOffset - (e.Delta.X * 60), _verticalOffset - (e.Delta.Y * step));
        }

        e.Handled = true;
    }

    protected override void OnPointerPressed(PointerPressedEventArgs e)
    {
        base.OnPointerPressed(e);
        Focus();
        var point = e.GetCurrentPoint(this);
        if (_document is not null && point.Properties.IsRightButtonPressed)
        {
            ShowMenu(point.Position);
            e.Handled = true;
            return;
        }

        if (_document is null || !point.Properties.IsLeftButtonPressed)
        {
            return;
        }

        var position = point.Position;
        int border = BorderAt(position);
        if (border >= 0)
        {
            _resizing = border;
            _resizeFrom = position.X;
            _resizeWidth = _widths[border];
            e.Pointer.Capture(this);
            return;
        }

        if (position.Y >= HeaderHeight && position.X >= GutterWidth)
        {
            Select((long)Math.Floor((position.Y - HeaderHeight + _verticalOffset) / RowHeight), ColumnAt(position.X - GutterWidth + _horizontalOffset));
        }
        else if (position.Y < HeaderHeight && position.X >= GutterWidth)
        {
            _pressedHeader = ColumnAt(position.X - GutterWidth + _horizontalOffset);
        }
    }

    /// <summary>What a click on a header does to the order: ascending, then descending, then the order of the file; another column starts again at ascending.</summary>
    internal static SortSpec? NextSort(SortSpec? current, int column) => current switch
    {
        { } sort when sort.Column == column => sort.Descending ? null : sort with { Descending = true },
        _ => new SortSpec(column, false),
    };

    private void ClickHeader(int column)
    {
        if (_document is { } document && column >= 0 && column < document.Columns.Count && !document.Columns[column].IsRepeated)
        {
            SortRequested?.Invoke(NextSort(document.Sort, column));
        }
    }

    /// <summary>The sorts that the menu at a position offers, for the column that is there.</summary>
    internal IReadOnlyList<(string Header, SortSpec? Sort)> SortChoices(Point position)
    {
        if (_document is not { } document || position.X < GutterWidth)
        {
            return [];
        }

        var column = document.Columns[ColumnAt(position.X - GutterWidth + _horizontalOffset)];
        var choices = new List<(string Header, SortSpec? Sort)>();
        if (!column.IsRepeated)
        {
            choices.Add(($"Sort {column.Name} ascending", new SortSpec(column.Index, false)));
            choices.Add(($"Sort {column.Name} descending", new SortSpec(column.Index, true)));
        }

        if (document.Sort is not null)
        {
            choices.Add(("Clear the sort", null));
        }

        return choices;
    }

    /// <summary>The menu of a header or of a cell: to show only the rows that have the same value, or have another one, or have any.</summary>
    private void ShowMenu(Point position)
    {
        var items = new List<Control>();
        foreach (var (header, condition) in MenuConditions(position))
        {
            var item = new MenuItem { Header = header };
            item.Click += (_, _) => FilterRequested?.Invoke(condition);
            items.Add(item);
        }

        var sorts = SortChoices(position);
        if (items.Count > 0 && sorts.Count > 0)
        {
            items.Add(new Separator());
        }

        foreach (var (header, sort) in sorts)
        {
            var item = new MenuItem { Header = header };
            item.Click += (_, _) => SortRequested?.Invoke(sort);
            items.Add(item);
        }

        if (items.Count > 0)
        {
            new ContextMenu { ItemsSource = items }.Open(this);
        }
    }

    /// <summary>What the menu at a position offers; a cell under it is selected.</summary>
    internal IReadOnlyList<(string Header, FilterCondition Condition)> MenuConditions(Point position)
    {
        if (_document is not { } document || position.X < GutterWidth)
        {
            return [];
        }

        int index = ColumnAt(position.X - GutterWidth + _horizontalOffset);
        var column = document.Columns[index];
        var conditions = new List<(string Header, FilterCondition Condition)>();
        if (position.Y >= HeaderHeight)
        {
            long row = (long)Math.Floor((position.Y - HeaderHeight + _verticalOffset) / RowHeight);
            if (row < 0 || row >= document.RowCount)
            {
                return [];
            }

            Select(row, index);
            conditions.AddRange(CellConditions(document, column, row));
        }

        var applicable = FilterOperators.For(column);
        var first = applicable.Contains(FilterOperator.Contains) ? FilterOperator.Contains : applicable[0];
        conditions.Add(($"Filter by {column.Name}…", new FilterCondition(column, first, string.Empty)));
        return conditions;
    }

    /// <summary>What a cell lets a person filter by: its value (or its being null), as it is, other than it, or above or below it.</summary>
    private static IEnumerable<(string Header, FilterCondition Condition)> CellConditions(ParquetDocument document, ColumnDescription column, long row)
    {
        if (column.IsRepeated)
        {
            yield break;
        }

        var cell = document.Cell(row, column.Index);
        var applicable = FilterOperators.For(column);
        if (cell.State == CellState.Null)
        {
            yield return ($"{column.Name} is null", new FilterCondition(column, FilterOperator.IsNull, string.Empty));
            yield return ($"{column.Name} is not null", new FilterCondition(column, FilterOperator.IsNotNull, string.Empty));
            yield break;
        }

        if (cell.State != CellState.Value)
        {
            yield break;
        }

        string value = document.FullText(row, column.Index) ?? cell.Text!;
        string shown = value.Length > 40 ? value[..40] + "…" : value;
        FilterOperator[] offered = [FilterOperator.EqualTo, FilterOperator.NotEqualTo, FilterOperator.GreaterThanOrEqual, FilterOperator.LessThanOrEqual];
        foreach (var filterOperator in offered.Where(applicable.Contains))
        {
            yield return ($"{column.Name} {FilterOperators.Label(filterOperator)} {shown}", new FilterCondition(column, filterOperator, value));
        }
    }

    protected override void OnPointerMoved(PointerEventArgs e)
    {
        base.OnPointerMoved(e);
        var position = e.GetPosition(this);
        if (_resizing >= 0)
        {
            _widths[_resizing] = Math.Max(MinColumnWidth, _resizeWidth + position.X - _resizeFrom);
            RebuildStarts();
            _texts.Clear();
            ViewChanged?.Invoke();
            InvalidateVisual();
            return;
        }

        Cursor = BorderAt(position) >= 0 ? new Cursor(StandardCursorType.SizeWestEast) : null;
        UpdateToolTip(position);
    }

    /// <summary>The tip of the header that the pointer is on: what is cut in it (the name, the smallest and the largest value) whole; and of a cell, its text.</summary>
    private void UpdateToolTip(Point position)
    {
        string? tip = null;
        if (_document is { } document && position.X >= GutterWidth)
        {
            int column = ColumnAt(position.X - GutterWidth + _horizontalOffset);
            if (position.Y < HeaderHeight)
            {
                var description = document.Columns[column];
                tip = document.StatsOf(column)?.Describe(description) ?? description.Name;
            }
            else if (position.Y < Bounds.Height)
            {
                long row = (long)Math.Floor((position.Y - HeaderHeight + _verticalOffset) / RowHeight);
                string? text = document.FullText(row, column);
                tip = text is { Length: > 24 } ? text : null;
            }
        }

        if (!string.Equals(ToolTip.GetTip(this) as string, tip, StringComparison.Ordinal))
        {
            ToolTip.SetTip(this, tip);
        }
    }

    protected override void OnPointerReleased(PointerReleasedEventArgs e)
    {
        base.OnPointerReleased(e);
        if (_resizing >= 0)
        {
            _resizing = -1;
            e.Pointer.Capture(null);
        }

        // A header that is pressed and released with the pointer still on it was clicked.
        int pressed = _pressedHeader;
        _pressedHeader = -1;
        var position = e.GetPosition(this);
        if (pressed >= 0 && position.Y < HeaderHeight && position.X >= GutterWidth && ColumnAt(position.X - GutterWidth + _horizontalOffset) == pressed)
        {
            ClickHeader(pressed);
        }
    }

    /// <summary>The column whose right border is at a position of the header, to drag it.</summary>
    private int BorderAt(Point position)
    {
        if (_document is null || position.Y > HeaderHeight || position.X < GutterWidth)
        {
            return -1;
        }

        double x = position.X - GutterWidth + _horizontalOffset;
        int column = ColumnAt(x);
        double right = _starts[column + 1];
        if (Math.Abs(x - right) <= ResizeHandle)
        {
            return column;
        }

        return column > 0 && Math.Abs(x - _starts[column]) <= ResizeHandle ? column - 1 : -1;
    }

    protected override void OnKeyDown(KeyEventArgs e)
    {
        base.OnKeyDown(e);
        if (_document is null || _document.RowCount == 0)
        {
            return;
        }

        if (SelectedRow < 0 && e.Key is Key.Down or Key.Up or Key.Left or Key.Right or Key.PageDown or Key.PageUp or Key.Home or Key.End)
        {
            // With nothing selected, the first key selects the cell that is at the top left of the screen.
            Select((long)Math.Floor(_verticalOffset / RowHeight), ColumnAt(_horizontalOffset));
            e.Handled = true;
            return;
        }

        long row = Math.Max(SelectedRow, 0);
        int column = Math.Max(SelectedColumn, 0);
        long page = Math.Max(1, (long)(ViewportHeight / RowHeight) - 1);
        bool control = (e.KeyModifiers & KeyModifiers.Control) != 0;
        switch (e.Key)
        {
            case Key.Down: row++; break;
            case Key.Up: row--; break;
            case Key.Left: column--; break;
            case Key.Right: column++; break;
            case Key.PageDown: row += page; break;
            case Key.PageUp: row -= page; break;
            case Key.Home when control: row = 0; break;
            case Key.End when control: row = _document.RowCount - 1; break;
            case Key.Home: column = 0; break;
            case Key.End: column = _widths.Length - 1; break;
            case Key.C when control:
                _ = CopyAsync();
                e.Handled = true;
                return;
            default: return;
        }

        Select(row, column);
        e.Handled = true;
    }

    /// <summary>Copies the text of the selected cell, all of it.</summary>
    public async Task CopyAsync()
    {
        if (_document is null || SelectedRow < 0 || TopLevel.GetTopLevel(this)?.Clipboard is not { } clipboard)
        {
            return;
        }

        await clipboard.SetTextAsync(_document.FullText(SelectedRow, SelectedColumn) ?? string.Empty);
    }
}
