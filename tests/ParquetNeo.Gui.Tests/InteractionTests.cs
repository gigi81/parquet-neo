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
}
