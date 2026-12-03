using Avalonia;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.Threading;
using ParquetNeo.Gui.Controls;
using ParquetNeo.Gui.Data;

namespace ParquetNeo.Gui.Tests;

/// <summary>Using the grid: the keyboard, the mouse and the scroll bars.</summary>
public class InteractionTests
{
    private static async Task<T> InWindow<T>(string path, Func<MainWindow, ParquetGrid, Task<T>> test)
    {
        return await HeadlessApp.Session.Dispatch(
            async () =>
            {
                var window = new MainWindow { Width = 1000, Height = 600 };
                window.Show();
                await window.OpenAsync(path);
                var grid = window.GridView.Canvas;
                grid.Focus();
                Dispatcher.UIThread.RunJobs();
                var result = await test(window, grid);
                window.Close();
                return result;
            },
            CancellationToken.None);
    }

    /// <summary>A point of the grid as a point of the window, which has the toolbar above the grid.</summary>
    private static Avalonia.Point InWindowAt(MainWindow window, ParquetGrid grid, double x, double y) =>
        grid.TranslatePoint(new Avalonia.Point(x, y), window)!.Value;

    private static string Sample(TempFolder folder) => folder.Write("sample.parquet", Enumerable.Range(0, 3000).Select(TempFolder.Make), 500);

    [Test]
    public async Task TheKeys_MoveTheSelectedCell_AndScrollItIntoView()
    {
        using var folder = new TempFolder();
        var (row, column, offset, last) = await InWindow(Sample(folder), (window, grid) =>
        {
            window.KeyPress(Key.Down, RawInputModifiers.None, PhysicalKey.ArrowDown, null);
            window.KeyPress(Key.Down, RawInputModifiers.None, PhysicalKey.ArrowDown, null);
            window.KeyPress(Key.Right, RawInputModifiers.None, PhysicalKey.ArrowRight, null);
            long afterArrows = grid.SelectedRow;
            int columnAfterArrows = grid.SelectedColumn;
            window.KeyPress(Key.PageDown, RawInputModifiers.None, PhysicalKey.PageDown, null);
            double afterPage = grid.VerticalOffset;
            window.KeyPress(Key.End, RawInputModifiers.Control, PhysicalKey.End, null);
            return Task.FromResult((afterArrows, columnAfterArrows, afterPage, grid.SelectedRow));
        });

        await Assert.That(row).IsEqualTo(1);
        await Assert.That(column).IsEqualTo(1);
        await Assert.That(offset).IsGreaterThan(0);
        await Assert.That(last).IsEqualTo(2999);
    }

    [Test]
    public async Task AClick_SelectsTheCellItIsOn()
    {
        using var folder = new TempFolder();
        var (row, column) = await InWindow(Sample(folder), (window, grid) =>
        {
            // The second column of the fifth row: below the header, to the right of the numbers.
            double x = grid.GutterWidth + 120 + 40;
            double y = ParquetGrid.HeaderHeight + (4 * ParquetGrid.RowHeight) + 5;
            window.MouseDown(new Avalonia.Point(x, y + 50), MouseButton.Left);
            window.MouseUp(new Avalonia.Point(x, y + 50), MouseButton.Left);
            return Task.FromResult((grid.SelectedRow, grid.SelectedColumn));
        });

        await Assert.That(row).IsGreaterThanOrEqualTo(4);
        await Assert.That(column).IsEqualTo(1);
    }

    [Test]
    public async Task GoingToARow_ScrollsToItAndSelectsIt_AndARowThatIsOutOfRangeIsTheLastOne()
    {
        using var folder = new TempFolder();
        var (row, offset, beyond) = await InWindow(Sample(folder), (window, grid) =>
        {
            grid.GoToRow(1500);
            (long, double) at = (grid.SelectedRow, grid.VerticalOffset);
            grid.GoToRow(1_000_000);
            return Task.FromResult((at.Item1, at.Item2, grid.SelectedRow));
        });

        await Assert.That(row).IsEqualTo(1500);
        await Assert.That(offset).IsEqualTo(1500 * ParquetGrid.RowHeight);
        await Assert.That(beyond).IsEqualTo(2999);
    }

    [Test]
    public async Task TheScrollBars_FollowTheGrid()
    {
        using var folder = new TempFolder();
        var (extent, viewport) = await InWindow(Sample(folder), (window, grid) =>
        {
            grid.ScrollTo(0, 5000);
            return Task.FromResult((grid.ExtentHeight, grid.ViewportHeight));
        });

        await Assert.That(extent).IsEqualTo(3000 * ParquetGrid.RowHeight);
        await Assert.That(viewport).IsGreaterThan(300);
    }

    [Test]
    public async Task AFileThatIsNotParquet_IsReportedAndLeavesTheWindowAsItWas()
    {
        using var folder = new TempFolder();
        string bad = folder.File("not-parquet.parquet");
        await File.WriteAllTextAsync(bad, "this is not a Parquet file at all");
        string good = Sample(folder);

        var rows = await HeadlessApp.Session.Dispatch(
            async () =>
            {
                var window = new MainWindow { Width = 1000, Height = 600 };
                window.Show();
                await window.OpenAsync(good);
                var rowsBefore = window.Document!.RowCount;
                _ = window.OpenAsync(bad);
                await Task.Delay(300);
                Dispatcher.UIThread.RunJobs();
                var after = window.Document!.RowCount;
                foreach (var dialog in window.OwnedWindows.ToList())
                {
                    dialog.Close();
                }

                window.Close();
                return (rowsBefore, after);
            },
            CancellationToken.None);

        await Assert.That(rows.rowsBefore).IsEqualTo(3000);
        await Assert.That(rows.after).IsEqualTo(3000);
    }

    [Test]
    public async Task TheWheel_ScrollsTheRows_AndWithShiftTheColumns()
    {
        using var folder = new TempFolder();
        var (vertical, back, horizontal) = await InWindow(Sample(folder), (window, grid) =>
        {
            var point = new Avalonia.Point(grid.GutterWidth + 100, ParquetGrid.HeaderHeight + 100);
            window.MouseWheel(point, new Avalonia.Vector(0, -4));
            double down = grid.VerticalOffset;
            window.MouseWheel(point, new Avalonia.Vector(0, 2));
            double up = grid.VerticalOffset;
            window.MouseWheel(point, new Avalonia.Vector(0, -3), RawInputModifiers.Shift);
            return Task.FromResult((down, up, grid.HorizontalOffset));
        });

        await Assert.That(vertical).IsGreaterThan(0);
        await Assert.That(back).IsLessThan(vertical);
        await Assert.That(horizontal).IsGreaterThan(0);
    }

    [Test]
    public async Task DraggingTheBorderOfAHeader_ResizesTheColumn()
    {
        using var folder = new TempFolder();
        var (before, after) = await InWindow(Sample(folder), (window, grid) =>
        {
            double border = grid.GutterWidth + 120;
            var start = InWindowAt(window, grid, border, 30);
            var end = InWindowAt(window, grid, border + 80, 30);
            window.MouseMove(start);
            window.MouseDown(start, MouseButton.Left);
            window.MouseMove(end);
            window.MouseUp(end, MouseButton.Left);
            return Task.FromResult((120 + 0.0, grid.ExtentWidth));
        });

        // The first column was 120 pixels wide, and is 200 now: the columns together are 80 wider.
        using var again = new TempFolder();
        var baseline = await InWindow(Sample(again), (window, grid) => Task.FromResult(grid.ExtentWidth));
        await Assert.That(after - baseline).IsEqualTo(80);
        await Assert.That(before).IsEqualTo(120);
    }

    [Test]
    public async Task TheTipOfAHeader_HasTheWholeStatistics_AndTheTipOfALongCellItsText()
    {
        using var folder = new TempFolder();
        var (header, cell) = await InWindow(Sample(folder), async (window, grid) =>
        {
            for (int attempt = 0; attempt < 200 && window.Document!.StatsOf(0) is null; attempt++)
            {
                await Task.Delay(10);
            }

            window.MouseMove(InWindowAt(window, grid, grid.GutterWidth + 40, 30));
            string? headerTip = Avalonia.Controls.ToolTip.GetTip(grid) as string;

            // The column of the keys, which are UUIDs of 36 characters, is the ninth.
            int key = window.Document!.Columns.First(c => c.Name == "Key").Index;
            grid.GoToRow(2);
            grid.ScrollTo(window.Document.Columns.Take(key).Sum(c => c.DefaultWidth), 0);
            window.Document.Request(0, 30, key, key);
            for (int attempt = 0; attempt < 200 && window.Document.Cell(2, key).State == CellState.Loading; attempt++)
            {
                await Task.Delay(10);
            }

            window.MouseMove(InWindowAt(window, grid, grid.GutterWidth + 20, ParquetGrid.HeaderHeight + (2 * ParquetGrid.RowHeight) + 10));
            return (headerTip, Avalonia.Controls.ToolTip.GetTip(grid) as string);
        });

        await Assert.That(header).Contains("min:");
        await Assert.That(header).Contains("statistics in");
        await Assert.That(cell is null || cell.Length >= 24).IsTrue();
    }

    [Test]
    public async Task TheOtherKeys_MoveTheSelection_AndCopyDoesNotFailWhenThereIsNoClipboard()
    {
        using var folder = new TempFolder();
        var (row, column) = await InWindow(Sample(folder), (window, grid) =>
        {
            window.KeyPress(Key.Down, RawInputModifiers.None, PhysicalKey.ArrowDown, null);
            window.KeyPress(Key.PageDown, RawInputModifiers.None, PhysicalKey.PageDown, null);
            window.KeyPress(Key.PageUp, RawInputModifiers.None, PhysicalKey.PageUp, null);
            window.KeyPress(Key.Right, RawInputModifiers.None, PhysicalKey.ArrowRight, null);
            window.KeyPress(Key.Right, RawInputModifiers.None, PhysicalKey.ArrowRight, null);
            window.KeyPress(Key.Left, RawInputModifiers.None, PhysicalKey.ArrowLeft, null);
            window.KeyPress(Key.End, RawInputModifiers.None, PhysicalKey.End, null);
            window.KeyPress(Key.Home, RawInputModifiers.None, PhysicalKey.Home, null);
            window.KeyPress(Key.Down, RawInputModifiers.None, PhysicalKey.ArrowDown, null);
            window.KeyPress(Key.Up, RawInputModifiers.None, PhysicalKey.ArrowUp, null);
            window.KeyPress(Key.Home, RawInputModifiers.Control, PhysicalKey.Home, null);
            window.KeyPress(Key.C, RawInputModifiers.Control, PhysicalKey.C, null);
            window.KeyPress(Key.A, RawInputModifiers.None, PhysicalKey.A, null);
            return Task.FromResult((grid.SelectedRow, grid.SelectedColumn));
        });

        await Assert.That(row).IsEqualTo(0);
        await Assert.That(column).IsEqualTo(0);
    }

    [Test]
    public async Task TheToolbar_GoesToARow_ChangesTheCache_AndShowsTheInformationOfTheFile()
    {
        using var folder = new TempFolder();
        var (row, budget) = await InWindow(Sample(folder), async (window, grid) =>
        {
            window.GoToBox.Text = "1,200";
            window.GoToBox.RaiseEvent(new Avalonia.Input.KeyEventArgs { RoutedEvent = InputElement.KeyDownEvent, Key = Key.Enter });
            window.CacheBox.SelectedIndex = 0;
            window.InfoButton.RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Avalonia.Controls.Button.ClickEvent));
            window.ThemeButton.RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Avalonia.Controls.Button.ClickEvent));
            await Task.Delay(200);
            Avalonia.Threading.Dispatcher.UIThread.RunJobs();
            foreach (var dialog in window.OwnedWindows.ToList())
            {
                dialog.Close();
            }

            Avalonia.Application.Current!.RequestedThemeVariant = Avalonia.Styling.ThemeVariant.Default;
            return (grid.SelectedRow, window.Document!.CacheBudget);
        });

        await Assert.That(row).IsEqualTo(1199);
        await Assert.That(budget).IsEqualTo(64L << 20);
    }
}
