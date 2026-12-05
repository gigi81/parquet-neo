using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Threading;
using ParquetNeo.Gui.Data;

namespace ParquetNeo.Gui.Controls;

/// <summary>
/// The panel at the side of the grid where the rows are filtered: a list of conditions (a column, what is asked of it, and a value), and
/// whether a row has to hold all of them or any one. A condition that is not complete or whose value is not valid says so and is left out.
/// </summary>
internal sealed class FilterPanel : Border
{
    private static readonly IBrush ErrorBrush = new SolidColorBrush(Color.Parse("#DC2626"));
    private static readonly IBrush LineBrush = new SolidColorBrush(Colors.Gray, 0.35);

    private readonly DispatcherTimer _debounce = new() { Interval = TimeSpan.FromMilliseconds(350) };
    private readonly StackPanel _list = new() { Spacing = 8 };
    private readonly List<ConditionRow> _rows = [];
    private readonly ComboBox _modeBox = new() { ItemsSource = new[] { "Rows that hold all", "Rows that hold any" }, SelectedIndex = 0, HorizontalAlignment = HorizontalAlignment.Stretch };
    private readonly CheckBox _caseBox = new() { Content = "Match case", Margin = new Thickness(0, 2, 0, 0) };
    private readonly TextBlock _hint = new()
    {
        Text = "Add a filter to show only some rows. A right click on a column or on a cell starts one.",
        TextWrapping = TextWrapping.Wrap,
        Opacity = 0.65,
        FontSize = 12,
    };

    private readonly TextBlock _status = new() { TextWrapping = TextWrapping.Wrap, FontSize = 12, Opacity = 0.8 };
    private ParquetDocument? _document;

    public FilterPanel()
    {
        Width = 340;
        Padding = new Thickness(12, 10);
        BorderThickness = new Thickness(1, 0, 0, 0);
        BorderBrush = LineBrush;

        var add = new Button { Content = "+ Add filter", Name = "AddFilterButton" };
        add.Click += (_, _) => AddFor(null);
        var clear = new Button { Content = "Clear", Name = "ClearFiltersButton", HorizontalAlignment = HorizontalAlignment.Right };
        clear.Click += (_, _) => Clear();

        var title = new TextBlock { Text = "Filters", FontWeight = FontWeight.SemiBold, FontSize = 15, VerticalAlignment = VerticalAlignment.Center };
        var header = new Grid { ColumnDefinitions = [new ColumnDefinition(GridLength.Star), new ColumnDefinition(GridLength.Auto)] };
        header.Children.Add(title);
        Grid.SetColumn(clear, 1);
        header.Children.Add(clear);

        var options = new StackPanel { Spacing = 4, Margin = new Thickness(0, 8, 0, 8), Children = { _modeBox, _caseBox } };
        var footer = new StackPanel { Spacing = 8, Children = { add, _status } };
        var body = new StackPanel { Spacing = 8, Children = { _list, _hint } };

        var layout = new DockPanel { LastChildFill = true };
        DockPanel.SetDock(header, Dock.Top);
        DockPanel.SetDock(options, Dock.Top);
        DockPanel.SetDock(footer, Dock.Bottom);
        layout.Children.Add(header);
        layout.Children.Add(options);
        layout.Children.Add(footer);
        layout.Children.Add(new ScrollViewer { Content = body, Margin = new Thickness(0, 0, 0, 8), HorizontalScrollBarVisibility = Avalonia.Controls.Primitives.ScrollBarVisibility.Disabled });
        Child = layout;

        _modeBox.SelectionChanged += (_, _) => Raise(immediately: true);
        _caseBox.IsCheckedChanged += (_, _) => Raise(immediately: true);
        _debounce.Tick += (_, _) =>
        {
            _debounce.Stop();
            Changed?.Invoke();
        };
        _modeBox.Name = "ModeBox";
        _caseBox.Name = "MatchCaseBox";
    }

    /// <summary>Raised when the filter is another one (a moment after a person stops typing).</summary>
    public event Action? Changed;

    /// <summary>What the panel says of how the scan is going.</summary>
    internal string? StatusText => _status.Text;

    /// <summary>The conditions in the panel.</summary>
    internal IReadOnlyList<ConditionRow> Rows => _rows;

    /// <summary>The filter that the panel says now: the conditions that are not complete or not valid are in it, and are left out when it is applied.</summary>
    public RowFilter GetFilter() => new(_rows.Select(row => row.Condition).ToArray(), _modeBox.SelectedIndex == 0, _caseBox.IsChecked == true);

    /// <summary>What the rows are filtered by, as text: it is the same while the filter is, whatever is typed that is not valid yet.</summary>
    public string Signature =>
        string.Join(';', _rows.Where(row => row.IsApplicable).Select(row => $"{row.Condition.Column.Index}:{(int)row.Condition.Operator}:{row.Condition.Value}"))
        + (_modeBox.SelectedIndex == 0 ? "&" : "|")
        + (_caseBox.IsChecked == true ? "C" : "c");

    /// <summary>How many conditions can be applied.</summary>
    public int ActiveCount => _rows.Count(row => row.IsApplicable);

    /// <summary>The columns that a condition that can be applied is about.</summary>
    public IReadOnlySet<int> ActiveColumns => _rows.Where(row => row.IsApplicable).Select(row => row.Condition.Column.Index).ToHashSet();

    /// <summary>The file whose columns the conditions are about; the conditions go.</summary>
    public void SetDocument(ParquetDocument? document)
    {
        _document = document;
        _rows.Clear();
        _list.Children.Clear();
        _hint.IsVisible = true;
        _status.Text = string.Empty;
    }

    /// <summary>Adds a condition: one that is made, or a new one on a column (the first one when none).</summary>
    public void Add(FilterCondition condition)
    {
        if (_document is null)
        {
            return;
        }

        var row = new ConditionRow(_document.Columns, condition, () => _caseBox.IsChecked == true);
        row.Removed += () =>
        {
            _rows.Remove(row);
            _list.Children.Remove(row.Root);
            _hint.IsVisible = _rows.Count == 0;
            Raise(immediately: true);
        };
        row.Edited += immediately => Raise(immediately);
        _rows.Add(row);
        _list.Children.Add(row.Root);
        _hint.IsVisible = false;
        row.Validate();
        Raise(immediately: true);
        if (condition.Value.Length == 0 && !FilterOperators.IsNullTest(condition.Operator))
        {
            row.ValueBox.Focus();
        }
    }

    /// <summary>Adds an empty condition on a column.</summary>
    public void AddFor(ColumnDescription? column)
    {
        if (_document is not { Columns.Count: > 0 } document)
        {
            return;
        }

        column ??= document.Columns[0];
        var applicable = FilterOperators.For(column);
        Add(new FilterCondition(column, applicable.Contains(FilterOperator.Contains) ? FilterOperator.Contains : applicable[0], string.Empty));
    }

    /// <summary>Removes the conditions.</summary>
    public void Clear()
    {
        if (_rows.Count == 0)
        {
            return;
        }

        _rows.Clear();
        _list.Children.Clear();
        _hint.IsVisible = true;
        Raise(immediately: true);
    }

    /// <summary>Says how the scan for the rows is going.</summary>
    public void ShowProgress(ParquetDocument? document)
    {
        if (document is null || !document.IsFiltered)
        {
            _status.Text = ActiveCount == 0 && _rows.Count > 0 ? "Nothing to apply yet: a value is missing or not valid." : string.Empty;
            _status.ClearValue(TextBlock.ForegroundProperty);
            return;
        }

        var progress = document.Progress;
        _status.ClearValue(TextBlock.ForegroundProperty);
        if (progress.Error is not null)
        {
            _status.Foreground = ErrorBrush;
            _status.Text = "The filter could not be applied: " + progress.Error;
            return;
        }

        string skipped = progress.GroupsSkipped > 0 ? $" {progress.GroupsSkipped} of {progress.Groups} row groups were not read: their statistics say that no row of them holds the filter." : string.Empty;
        _status.Text = progress.Active
            ? $"Looking for rows: {progress.GroupsDone} of {progress.Groups} row groups done, {Humanize.Count(progress.Rows)} rows so far."
            : $"{Humanize.Count(progress.Rows)} of {Humanize.Count(document.TotalRows)} rows hold the filter.{skipped}";
    }

    private void Raise(bool immediately)
    {
        _debounce.Stop();
        if (immediately)
        {
            Changed?.Invoke();
        }
        else
        {
            _debounce.Start();
        }
    }

    /// <summary>A condition of the panel: a column, what is asked of it, and a value.</summary>
    internal sealed class ConditionRow
    {
        private readonly IReadOnlyList<ColumnDescription> _columns;
        private readonly Func<bool> _matchCase;
        private readonly TextBlock _error = new() { Foreground = ErrorBrush, FontSize = 12, TextWrapping = TextWrapping.Wrap, IsVisible = false };
        private IReadOnlyList<FilterOperator> _operators = [];
        private bool _updating;

        public ConditionRow(IReadOnlyList<ColumnDescription> columns, FilterCondition condition, Func<bool> matchCase)
        {
            _columns = columns;
            _matchCase = matchCase;
            ColumnBox = new ComboBox { ItemsSource = columns.Select(c => c.Name).ToArray(), SelectedIndex = condition.Column.Index, HorizontalAlignment = HorizontalAlignment.Stretch };
            OperatorBox = new ComboBox { Width = 130 };
            ValueBox = new TextBox { Text = condition.Value, PlaceholderText = "value", HorizontalAlignment = HorizontalAlignment.Stretch };
            var remove = new Button { Content = "✕", Padding = new Thickness(8, 4), VerticalAlignment = VerticalAlignment.Center };
            ToolTip.SetTip(remove, "Remove this filter");

            ShowOperators(condition.Column, condition.Operator);

            var grid = new Grid
            {
                ColumnDefinitions = [new ColumnDefinition(GridLength.Auto), new ColumnDefinition(GridLength.Star), new ColumnDefinition(GridLength.Auto)],
                RowDefinitions = [new RowDefinition(GridLength.Auto), new RowDefinition(GridLength.Auto), new RowDefinition(GridLength.Auto)],
                RowSpacing = 6,
                ColumnSpacing = 6,
            };
            Place(grid, ColumnBox, 0, 0, columnSpan: 2);
            Place(grid, remove, 0, 2);
            Place(grid, OperatorBox, 1, 0);
            Place(grid, ValueBox, 1, 1, columnSpan: 2);
            Place(grid, _error, 2, 0, columnSpan: 3);
            Root = new Border
            {
                Child = grid,
                Padding = new Thickness(8),
                CornerRadius = new CornerRadius(6),
                BorderThickness = new Thickness(1),
                BorderBrush = LineBrush,
            };

            ColumnBox.SelectionChanged += (_, _) =>
            {
                if (!_updating && ColumnBox.SelectedIndex >= 0)
                {
                    ShowOperators(_columns[ColumnBox.SelectedIndex], Operator);
                    Validate();
                    Edited?.Invoke(true);
                }
            };
            OperatorBox.SelectionChanged += (_, _) =>
            {
                if (!_updating)
                {
                    ValueBox.IsVisible = !FilterOperators.IsNullTest(Operator);
                    Validate();
                    Edited?.Invoke(true);
                }
            };
            ValueBox.TextChanged += (_, _) =>
            {
                Validate();
                Edited?.Invoke(false);
            };
            remove.Click += (_, _) => Removed?.Invoke();
        }

        public event Action? Removed;

        /// <summary>Raised when the condition was edited; whether the value was not typed, so that there is no need to wait for more of it.</summary>
        public event Action<bool>? Edited;

        public Border Root { get; }

        public ComboBox ColumnBox { get; }

        public ComboBox OperatorBox { get; }

        public TextBox ValueBox { get; }

        public string? Error => _error.IsVisible ? _error.Text : null;

        public FilterOperator Operator => _operators.Count == 0 || OperatorBox.SelectedIndex < 0 ? FilterOperator.EqualTo : _operators[OperatorBox.SelectedIndex];

        public FilterCondition Condition => new(_columns[Math.Max(0, ColumnBox.SelectedIndex)], Operator, ValueBox.Text ?? string.Empty);

        /// <summary>Whether the condition is complete and valid, so that it filters.</summary>
        public bool IsApplicable => Condition.TryCompile(_matchCase(), out var compiled, out _) && compiled is not null;

        /// <summary>Checks the value, and says what is wrong with it.</summary>
        public void Validate()
        {
            Condition.TryCompile(_matchCase(), out _, out string? error);
            _error.Text = error;
            _error.IsVisible = error is not null;
        }

        private static void Place(Grid grid, Control control, int row, int column, int columnSpan = 1)
        {
            Grid.SetRow(control, row);
            Grid.SetColumn(control, column);
            Grid.SetColumnSpan(control, columnSpan);
            grid.Children.Add(control);
        }

        /// <summary>Lists what can be asked of a column, and keeps what was asked when it can still be.</summary>
        private void ShowOperators(ColumnDescription column, FilterOperator wanted)
        {
            _updating = true;
            try
            {
                _operators = FilterOperators.For(column);
                OperatorBox.ItemsSource = _operators.Select(FilterOperators.Label).ToArray();
                int index = _operators.ToList().IndexOf(wanted);
                OperatorBox.SelectedIndex = index >= 0 ? index : 0;
                ValueBox.IsVisible = !FilterOperators.IsNullTest(Operator);
            }
            finally
            {
                _updating = false;
            }
        }
    }
}
