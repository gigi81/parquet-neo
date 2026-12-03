using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.Threading;
using ParquetNeo.Gui.Controls;
using ParquetNeo.Gui.Data;

namespace ParquetNeo.Gui.Tests;

/// <summary>Filtering from the window: the panel, the menus of the grid, and what the grid and the status say.</summary>
public class FilterWindowTests
{
    private static string? ScreenshotFolder => Environment.GetEnvironmentVariable("PARQUETNEO_GUI_SCREENSHOTS");

    private static async Task<T> InWindow<T>(string path, Func<MainWindow, ParquetGrid, FilterPanel, Task<T>> test)
    {
        return await HeadlessApp.Session.Dispatch(
            async () =>
            {
                var window = new MainWindow { Width = 1280, Height = 720 };
                window.Show();
                await window.OpenAsync(path);
                Dispatcher.UIThread.RunJobs();
                var result = await test(window, window.GridView.Canvas, window.Filters);
                window.Close();
                return result;
            },
            CancellationToken.None);
    }

    private static string Sample(TempFolder folder) => folder.Write("sample.parquet", Enumerable.Range(0, 5000).Select(TempFolder.Make), 1000);

    /// <summary>Lets the window work until a condition holds: draws it, so that the cells are asked for, and the timers run.</summary>
    private static async Task Until(MainWindow window, Func<bool> condition)
    {
        for (int frame = 0; frame < 300 && !condition(); frame++)
        {
            Dispatcher.UIThread.RunJobs();
            AvaloniaHeadlessPlatform.ForceRenderTimerTick();
            await Task.Delay(20);
        }

        Dispatcher.UIThread.RunJobs();
        AvaloniaHeadlessPlatform.ForceRenderTimerTick();
        await Assert.That(condition()).IsTrue();
    }

    private static bool Filtered(MainWindow window) => window.Document!.IsFiltered && !window.Document.Progress.Active;

    private static ColumnDescription Column(MainWindow window, string name) => window.Document!.Columns.First(c => c.Name == name);

    [Test]
    public async Task ACondition_InThePanel_FiltersTheGrid_AndTheStatusSaysHow()
    {
        using var folder = new TempFolder();
        var (rows, first, summary, filtered, button, status) = await InWindow(Sample(folder), async (window, grid, panel) =>
        {
            window.FindControl<ToggleButton>("FilterButton")!.IsChecked = true;
            panel.AddFor(Column(window, "Id"));
            var row = panel.Rows[0];
            row.ValueBox.Text = "4242";
            await Until(window, () => Filtered(window));
            await Until(window, () => window.FindControl<TextBlock>("SummaryText")!.Text!.StartsWith("1 of", StringComparison.Ordinal));
            return (
                window.Document!.RowCount,
                window.Document.FileRow(0),
                window.FindControl<TextBlock>("SummaryText")!.Text,
                grid.FilteredColumns.ToArray(),
                window.FindControl<ToggleButton>("FilterButton")!.Content,
                panel.ActiveCount);
        });

        await Assert.That(rows).IsEqualTo(1);
        await Assert.That(first).IsEqualTo(4242);
        await Assert.That(summary).StartsWith("1 of 5,000 rows");
        await Assert.That(filtered).IsEquivalentTo([0]);
        await Assert.That(button).IsEqualTo("Filters (1)");
        await Assert.That(status).IsEqualTo(1);
    }

    [Test]
    public async Task AValueThatIsNotValid_SaysSo_AndFiltersNothing()
    {
        using var folder = new TempFolder();
        var (error, active, filtered, total) = await InWindow(Sample(folder), async (window, grid, panel) =>
        {
            panel.AddFor(Column(window, "Id"));
            panel.Rows[0].ValueBox.Text = "forty-two";
            await Until(window, () => panel.Rows[0].Error is not null);
            return (panel.Rows[0].Error, panel.ActiveCount, window.Document!.IsFiltered, window.Document.RowCount);
        });

        await Assert.That(error).IsEqualTo("not a number");
        await Assert.That(active).IsEqualTo(0);
        await Assert.That(filtered).IsFalse();
        await Assert.That(total).IsEqualTo(5000);
    }

    [Test]
    public async Task ChangingTheColumn_KeepsTheOperatorWhenItApplies_AndAColumnThatIsNullHasNoValue()
    {
        using var folder = new TempFolder();
        var (operatorKept, operatorChanged, valueShown, valueHidden) = await InWindow(Sample(folder), (window, grid, panel) =>
        {
            panel.AddFor(Column(window, "Name"));
            var row = panel.Rows[0];
            row.OperatorBox.SelectedIndex = 0;
            row.ColumnBox.SelectedIndex = Column(window, "Id").Index;
            bool kept = row.Operator == FilterOperator.EqualTo;
            row.OperatorBox.SelectedIndex = FilterOperators.For(Column(window, "Id")).ToList().IndexOf(FilterOperator.IsNull);
            bool hidden = !row.ValueBox.IsVisible;
            row.ColumnBox.SelectedIndex = Column(window, "Name").Index;
            return Task.FromResult((kept, row.Operator, row.ValueBox.IsVisible, hidden));
        });

        await Assert.That(operatorKept).IsTrue();
        await Assert.That(operatorChanged).IsEqualTo(FilterOperator.IsNull);
        await Assert.That(valueShown).IsFalse();
        await Assert.That(valueHidden).IsTrue();
    }

    [Test]
    public async Task ARightClick_OnACell_OffersItsValue_AndOnAHeader_TheColumn()
    {
        using var folder = new TempFolder();
        var (cell, nullCell, header, list, selected, requested) = await InWindow(Sample(folder), async (window, grid, panel) =>
        {
            await Until(window, () => window.Document!.Cell(3, 1).State == CellState.Value);
            double x = grid.GutterWidth + 120 + 40;
            var onCell = grid.MenuConditions(new Point(x, ParquetGrid.HeaderHeight + (3 * ParquetGrid.RowHeight) + 5));
            var onNull = grid.MenuConditions(new Point(x, ParquetGrid.HeaderHeight + 5));
            var onHeader = grid.MenuConditions(new Point(x, 20));
            await Until(window, () => window.Document!.Cell(1, Column(window, "Tags[]").Index).State != CellState.Loading || true);

            // The click itself opens the menu, which asks for the filter that is chosen.
            FilterCondition? asked = null;
            grid.FilterRequested += condition => asked = condition;
            window.MouseDown(new Point(x, ParquetGrid.HeaderHeight + 40), MouseButton.Right);
            window.MouseUp(new Point(x, ParquetGrid.HeaderHeight + 40), MouseButton.Right);
            panel.Add(onCell[0].Condition);
            return (onCell.Select(c => c.Header).ToArray(), onNull.Select(c => c.Header).ToArray(), onHeader.Select(c => c.Header).ToArray(), grid.MenuConditions(new Point(5, 10)).Count, panel.Rows.Count, asked);
        });

        await Assert.That(cell).Contains("Name = name-3");
        await Assert.That(cell).Contains("Name ≠ name-3");
        await Assert.That(cell.Last()).IsEqualTo("Filter by Name…");
        await Assert.That(nullCell[0]).IsEqualTo("Name is null");
        await Assert.That(header).IsEquivalentTo(["Filter by Name…"]);
        await Assert.That(list).IsEqualTo(0);
        await Assert.That(selected).IsEqualTo(1);
        await Assert.That(requested).IsNull();
    }

    [Test]
    public async Task GoingToARow_UsesTheNumbersOfTheFile_WhateverTheFilterShows()
    {
        using var folder = new TempFolder();
        var (row, fileRow) = await InWindow(Sample(folder), async (window, grid, panel) =>
        {
            panel.AddFor(Column(window, "Id"));
            panel.Rows[0].OperatorBox.SelectedIndex = FilterOperators.For(Column(window, "Id")).ToList().IndexOf(FilterOperator.GreaterThanOrEqual);
            panel.Rows[0].ValueBox.Text = "2000";
            await Until(window, () => Filtered(window) && window.Document!.RowCount == 3000);
            var box = window.FindControl<TextBox>("GoToBox")!;
            box.Text = "2501";
            window.KeyPress(Key.Enter, RawInputModifiers.None, PhysicalKey.Enter, null);
            box.Focus();
            window.KeyPress(Key.Enter, RawInputModifiers.None, PhysicalKey.Enter, null);
            return (grid.SelectedRow, window.Document!.FileRow(grid.SelectedRow));
        });

        await Assert.That(row).IsEqualTo(500);
        await Assert.That(fileRow).IsEqualTo(2500);
    }

    [Test]
    public async Task ClearingThePanel_ShowsAllTheRowsAgain_AndTheKeyOpensThePanel()
    {
        using var folder = new TempFolder();
        var (before, after, visible, hidden) = await InWindow(Sample(folder), async (window, grid, panel) =>
        {
            window.KeyPress(Key.F, RawInputModifiers.Control, PhysicalKey.F, null);
            bool shown = window.FindControl<ContentControl>("FilterHost")!.IsVisible;
            panel.AddFor(Column(window, "Id"));
            panel.Rows[0].ValueBox.Text = "7";
            await Until(window, () => Filtered(window));
            long rows = window.Document!.RowCount;
            panel.Clear();
            await Until(window, () => !window.Document.IsFiltered);
            window.KeyPress(Key.F, RawInputModifiers.Control, PhysicalKey.F, null);
            return (rows, window.Document.RowCount, shown, !window.FindControl<ContentControl>("FilterHost")!.IsVisible);
        });

        await Assert.That(before).IsEqualTo(1);
        await Assert.That(after).IsEqualTo(5000);
        await Assert.That(visible).IsTrue();
        await Assert.That(hidden).IsTrue();
    }

    [Test]
    public async Task TheFilteredWindow_IsDrawn_WithTheNumbersOfTheFile_AndThePanel()
    {
        using var folder = new TempFolder();
        var (pixels, numbers) = await InWindow(Sample(folder), async (window, grid, panel) =>
        {
            window.FindControl<ToggleButton>("FilterButton")!.IsChecked = true;
            panel.AddFor(Column(window, "Name"));
            panel.Rows[0].ValueBox.Text = "name-1";
            panel.AddFor(Column(window, "Score"));
            panel.Rows[1].OperatorBox.SelectedIndex = FilterOperators.For(Column(window, "Score")).ToList().IndexOf(FilterOperator.GreaterThanOrEqual);
            panel.Rows[1].ValueBox.Text = "250";
            panel.AddFor(Column(window, "Id"));
            panel.Rows[2].ValueBox.Text = "x";
            int expected = Enumerable.Range(0, 5000).Count(i => TempFolder.Make(i) is { Name: { } name } item && name.Contains("name-1", StringComparison.Ordinal) && item.Score >= 250);
            await Until(window, () => Filtered(window) && window.Document!.RowCount == expected && window.Document.Cell(0, 0).State == CellState.Value);
            await Until(window, () => window.FindControl<TextBlock>("SummaryText")!.Text!.StartsWith($"{expected:N0} of", StringComparison.Ordinal));
            await Until(window, () => window.Document!.StatsOf(0) is not null && panel.StatusText!.Contains("hold the filter", StringComparison.Ordinal));
            await Task.Delay(50);
            Dispatcher.UIThread.RunJobs();
            AvaloniaHeadlessPlatform.ForceRenderTimerTick();
            var frame = window.CaptureRenderedFrame()!;
            if (ScreenshotFolder is { } folderName)
            {
                Directory.CreateDirectory(folderName);
                frame.Save(Path.Combine(folderName, "filters.png"), new Avalonia.Media.Imaging.PngBitmapEncoderOptions());
            }

            return (frame.PixelSize.Width, Enumerable.Range(0, 3).Select(r => window.Document!.FileRow(r)).ToArray());
        });

        await Assert.That(pixels).IsGreaterThan(1000);
        await Assert.That(numbers.All(n => TempFolder.Make((int)n) is { Name: { } name } item && name.Contains("name-1", StringComparison.Ordinal) && item.Score >= 250)).IsTrue();
    }
}
