using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Platform.Storage;
using Avalonia.Styling;
using Avalonia.Threading;
using ParquetNeo.Gui.Controls;
using ParquetNeo.Gui.Data;

namespace ParquetNeo.Gui;

public sealed partial class MainWindow : Window
{
    private static readonly (string Label, long Bytes)[] CacheSizes =
    [
        ("Cache 64 MB", 64L << 20),
        ("Cache 128 MB", 128L << 20),
        ("Cache 256 MB", 256L << 20),
        ("Cache 512 MB", 512L << 20),
        ("Cache 1 GB", 1L << 30),
        ("Cache 2 GB", 2L << 30),
    ];

    private readonly ParquetGridView _grid = new();
    private readonly FilterPanel _filters = new();
    private readonly DispatcherTimer _status = new() { Interval = TimeSpan.FromMilliseconds(250) };
    private ParquetDocument? _document;
    private long _cacheBytes = ParquetDocument.DefaultCacheBytes;
    private string _appliedFilter = string.Empty;

    public MainWindow()
    {
        InitializeComponent();
        GridHost.Content = _grid;
        FilterHost.Content = _filters;
        _grid.Canvas.SelectionChanged += ShowSelection;
        _grid.Canvas.FilterRequested += condition =>
        {
            FilterButton.IsChecked = true;
            _filters.Add(condition);
        };
        _grid.Canvas.SortRequested += sort =>
        {
            _document?.SetSort(sort);
            _grid.Canvas.ResetRows();
            ShowStatus();
        };
        _filters.Changed += ApplyFilters;
        FilterButton.IsCheckedChanged += (_, _) => FilterHost.IsVisible = FilterButton.IsChecked == true;

        foreach (var (label, _) in CacheSizes)
        {
            CacheBox.Items.Add(label);
        }

        CacheBox.SelectedIndex = Array.FindIndex(CacheSizes, size => size.Bytes == _cacheBytes);
        CacheBox.SelectionChanged += (_, _) =>
        {
            if (CacheBox.SelectedIndex >= 0)
            {
                _cacheBytes = CacheSizes[CacheBox.SelectedIndex].Bytes;
                if (_document is not null)
                {
                    _document.CacheBudget = _cacheBytes;
                }
            }
        };

        OpenButton.Click += async (_, _) => await ChooseFileAsync();
        ThemeButton.Click += (_, _) => CycleTheme();
        InfoButton.Click += async (_, _) => await ShowInfoAsync();
        GoToBox.KeyDown += GoToKeyDown;
        KeyDown += (sender, e) =>
        {
            if (e.Key == Key.O && (e.KeyModifiers & KeyModifiers.Control) != 0)
            {
                _ = ChooseFileAsync();
                e.Handled = true;
            }
            else if (e.Key == Key.F && (e.KeyModifiers & KeyModifiers.Control) != 0 && FilterButton.IsEnabled)
            {
                FilterButton.IsChecked = FilterButton.IsChecked != true;
                e.Handled = true;
            }
        };

        AddHandler(DragDrop.DragOverEvent, (_, e) => e.DragEffects = DragDropEffects.Copy);
        AddHandler(DragDrop.DropEvent, OnDrop);

        _status.Tick += (_, _) => ShowStatus();
        _status.Start();
        Closed += (_, _) =>
        {
            _status.Stop();
            _grid.Document = null;
            DisposeInBackground(_document);
        };

        Opened += (_, _) =>
        {
            string[] arguments = Environment.GetCommandLineArgs();
            if (arguments.Length > 1 && File.Exists(arguments[1]))
            {
                _ = OpenAsync(arguments[1]);
            }
        };
    }

    /// <summary>The grid that shows the file.</summary>
    internal ParquetGridView GridView => _grid;

    /// <summary>The panel where the rows are filtered.</summary>
    internal FilterPanel Filters => _filters;

    /// <summary>The file that is open, or <c>null</c>.</summary>
    internal ParquetDocument? Document => _document;

    /// <summary>Opens a file: its footer is read away from the thread of the window, and then the grid shows it; the rows are read as they are scrolled to.</summary>
    public async Task OpenAsync(string path)
    {
        try
        {
            PathText.Text = $"Opening {path}…";
            var document = await Task.Run(() => ParquetDocument.Open(path, _cacheBytes));
            var old = _document;
            _document = document;
            _grid.Document = document;
            DisposeInBackground(old);
            _filters.SetDocument(document);
            _appliedFilter = _filters.Signature;
            UpdateFilterButton();
            EmptyState.IsVisible = false;
            InfoButton.IsEnabled = true;
            FilterButton.IsEnabled = true;
            PathText.Text = path;
            Title = $"{Path.GetFileName(path)} - ParquetNeo";
            _grid.Canvas.Focus();
            ShowStatus();
        }
        catch (Exception exception) when (exception is not OutOfMemoryException)
        {
            PathText.Text = path;
            await ShowMessageAsync("This file cannot be opened", exception.Message);
        }
    }

    /// <summary>The workers of a document that is let go of stop on their own time: the window does not wait for them.</summary>
    private static void DisposeInBackground(ParquetDocument? document) => _ = document?.DisposeAsync().AsTask();

    private async Task ChooseFileAsync()
    {
        var files = await StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions
        {
            Title = "Open a Parquet file",
            AllowMultiple = false,
            FileTypeFilter = [new FilePickerFileType("Parquet files") { Patterns = ["*.parquet", "*.pq", "*.parq"] }, FilePickerFileTypes.All],
        });
        if (files.Count == 1 && files[0].TryGetLocalPath() is { } path)
        {
            await OpenAsync(path);
        }
    }

    private void OnDrop(object? sender, DragEventArgs e)
    {
        var file = e.DataTransfer.TryGetFiles()?.FirstOrDefault();
        if (file?.TryGetLocalPath() is { } path)
        {
            _ = OpenAsync(path);
        }
    }

    /// <summary>Shows the rows that the filters of the panel let through; nothing is done when they are still the same ones.</summary>
    private void ApplyFilters()
    {
        if (_document is not { } document)
        {
            return;
        }

        UpdateFilterButton();
        _grid.Canvas.FilteredColumns = _filters.ActiveColumns;
        string signature = _filters.Signature;
        if (signature == _appliedFilter)
        {
            return;
        }

        _appliedFilter = signature;
        document.SetFilter(_filters.ActiveCount == 0 ? null : _filters.GetFilter());
        _grid.Canvas.ResetRows();
        ShowStatus();
    }

    private void UpdateFilterButton() => FilterButton.Content = _filters.ActiveCount > 0 ? $"Filters ({_filters.ActiveCount})" : "Filters";

    private void GoToKeyDown(object? sender, KeyEventArgs e)
    {
        if (e.Key == Key.Enter && _document is { } document && long.TryParse(GoToBox.Text?.Replace(",", string.Empty, StringComparison.Ordinal).Trim(), out long row))
        {
            // The numbers of the rows are the places of the rows in the file, filtered or not.
            _grid.Canvas.GoToRow(document.RowOfFileRow(row - 1));
            _grid.Canvas.Focus();
            e.Handled = true;
        }
    }

    private void CycleTheme()
    {
        if (Application.Current is { } app)
        {
            app.RequestedThemeVariant = NextTheme(app.RequestedThemeVariant);
            ThemeButton.Content = app.RequestedThemeVariant == ThemeVariant.Default ? "Theme: system" : $"Theme: {app.RequestedThemeVariant}";
        }
    }

    private static ThemeVariant NextTheme(ThemeVariant? current)
    {
        if (current == ThemeVariant.Light)
        {
            return ThemeVariant.Dark;
        }

        return current == ThemeVariant.Dark ? ThemeVariant.Default : ThemeVariant.Light;
    }

    private void ShowSelection()
    {
        var document = _document;
        if (document is null || _grid.Canvas.SelectedRow < 0)
        {
            SelectionText.Text = string.Empty;
            return;
        }

        long row = _grid.Canvas.SelectedRow;
        var column = document.Columns[_grid.Canvas.SelectedColumn];
        string value = document.FullText(row, column.Index) ?? (document.Cell(row, column.Index).State == CellState.Loading ? "…" : "null");
        SelectionText.Text = $"row {Humanize.Count(document.FileRow(row) + 1)} · {column.Name} · {(value.Length > 300 ? value[..300] + "…" : value)}";
    }

    private void ShowStatus()
    {
        var document = _document;
        if (document is null)
        {
            LoadText.Text = string.Empty;
            return;
        }

        string rows = document.IsFiltered ? $"{Humanize.Count(document.RowCount)} of {Humanize.Count(document.TotalRows)} rows" : $"{Humanize.Count(document.TotalRows)} rows";
        SummaryText.Text = $"{rows} · {Humanize.Count(document.Columns.Count)} columns · {document.RowGroupCount} row groups · {Humanize.Bytes(document.FileSize)}{SortText(document)}";
        _filters.ShowProgress(document);
        int loading = document.Loading;
        LoadText.Text = $"{(loading > 0 ? $"reading {loading} · " : string.Empty)}memory {Humanize.Bytes(document.CacheBytes)}";
        if (_grid.Canvas.SelectedRow >= 0)
        {
            ShowSelection();
        }
    }

    /// <summary>What is said of the order of the rows: by which column, or how far the reading of it is, or why it is not.</summary>
    internal static string SortText(ParquetDocument document)
    {
        if (document.Sort is not { } sort)
        {
            return string.Empty;
        }

        string column = document.Columns[sort.Column].Name;
        var progress = document.SortProgress;
        if (progress.Error is { } error)
        {
            return $" · not sorted by {column}: {error}";
        }

        if (progress.Active)
        {
            return progress.Groups > 0 ? $" · sorting by {column}: {progress.Phase} {progress.GroupsDone} of {progress.Groups}" : $" · sorting by {column}: {progress.Phase}";
        }

        return $" · sorted by {column} {(sort.Descending ? "▼" : "▲")}";
    }

    private async Task ShowInfoAsync()
    {
        if (_document is not { } document)
        {
            return;
        }

        var lines = new List<string>
        {
            $"File: {document.Path}",
            $"Size: {Humanize.Bytes(document.FileSize)}",
            $"Rows: {Humanize.Count(document.TotalRows)}   Row groups: {document.RowGroupCount}   Columns: {document.Columns.Count}",
            $"Created by: {document.CreatedBy ?? "unknown"}   Format version: {document.FormatVersion}",
        };
        lines.AddRange(document.GetKeyValueMetadata().Select(pair => $"{pair.Key}: {(pair.Value is { Length: > 400 } value ? value[..400] + "…" : pair.Value)}"));
        await ShowMessageAsync("File information", string.Join(Environment.NewLine, lines));
    }

    private async Task ShowMessageAsync(string title, string message)
    {
        var close = new Button { Content = "Close", HorizontalAlignment = Avalonia.Layout.HorizontalAlignment.Right };
        var dialog = new Window
        {
            Title = title,
            Width = 640,
            Height = 360,
            WindowStartupLocation = WindowStartupLocation.CenterOwner,
            Content = new DockPanel
            {
                Margin = new Thickness(16),
                LastChildFill = true,
                Children =
                {
                    Docked(close, Dock.Bottom),
                    new ScrollViewer { Content = new SelectableTextBlock { Text = message, TextWrapping = Avalonia.Media.TextWrapping.Wrap } },
                },
            },
        };
        close.Click += (_, _) => dialog.Close();
        await dialog.ShowDialog(this);
    }

    private static T Docked<T>(T control, Dock dock)
        where T : Control
    {
        DockPanel.SetDock(control, dock);
        return control;
    }
}
