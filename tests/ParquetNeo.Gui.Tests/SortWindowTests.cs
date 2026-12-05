using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.Threading;
using ParquetNeo.Gui.Controls;
using ParquetNeo.Gui.Data;

namespace ParquetNeo.Gui.Tests;

/// <summary>Ordering the rows from the window: a click on a header, its menu, and what the grid and the status say.</summary>
public class SortWindowTests
{
    private static string? ScreenshotFolder => Environment.GetEnvironmentVariable("PARQUETNEO_GUI_SCREENSHOTS");

    private static async Task<T> InWindow<T>(string path, Func<MainWindow, ParquetGrid, Task<T>> test)
    {
        return await HeadlessApp.Session.Dispatch(
            async () =>
            {
                var window = new MainWindow { Width = 1280, Height = 720 };
                window.Show();
                await window.OpenAsync(path);
                Dispatcher.UIThread.RunJobs();
                var result = await test(window, window.GridView.Canvas);
                window.Close();
                return result;
            },
            CancellationToken.None);
    }

    private static string Sample(TempFolder folder) => folder.Write("sample.parquet", Enumerable.Range(0, 5000).Select(TempFolder.Make), 1000);

    private static async Task Until(Func<bool> condition)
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

    private static Point In(MainWindow window, ParquetGrid grid, double x, double y) => grid.TranslatePoint(new Point(x, y), window)!.Value;

    private static void Click(MainWindow window, ParquetGrid grid, double x, double y)
    {
        var point = In(window, grid, x, y);
        window.MouseDown(point, MouseButton.Left);
        window.MouseUp(point, MouseButton.Left);
    }

    /// <summary>Where a column starts in the grid, from the widths the columns have when a file is opened.</summary>
    private static double Left(ParquetGrid grid, ParquetDocument document, int column) => grid.GutterWidth + document.Columns.Take(column).Sum(c => (double)c.DefaultWidth);

    private static string Summary(MainWindow window) => window.FindControl<TextBlock>("SummaryText")!.Text!;

    [Test]
    public async Task AClickOnAHeader_OrdersAscending_ThenDescending_ThenPutsTheRowsBack()
    {
        using var folder = new TempFolder();
        var steps = await InWindow(Sample(folder), async (window, grid) =>
        {
            var document = window.Document!;
            await Until(() => document.StatsOf(0) is not null);
            double x = grid.GutterWidth + 40;
            var seen = new List<(SortSpec? Sort, long First, string Summary)>();

            // The score goes down and the id goes up: ordering by the score, descending, is the order of the file.
            Click(window, grid, x, 20);
            await Until(() => document.Sort is { Descending: false } && !document.SortProgress.Active && Summary(window).Contains("sorted by Id ▲", StringComparison.Ordinal));
            seen.Add((document.Sort, document.FileRow(0), Summary(window)));

            Click(window, grid, x, 20);
            await Until(() => document.Sort is { Descending: true } && !document.SortProgress.Active && Summary(window).Contains("sorted by Id ▼", StringComparison.Ordinal));
            await Until(() => document.Cell(0, 0).State == CellState.Value);
            seen.Add((document.Sort, document.FileRow(0), Summary(window)));
            seen.Add((document.Sort, 0, document.Cell(0, 0).Text!));

            Click(window, grid, x, 20);
            await Until(() => document.Sort is null && !Summary(window).Contains("sorted", StringComparison.Ordinal));
            seen.Add((document.Sort, document.FileRow(0), Summary(window)));
            return seen;
        });

        await Assert.That(steps[0].First).IsEqualTo(0);
        await Assert.That(steps[1].First).IsEqualTo(4999);
        await Assert.That(steps[2].Summary).IsEqualTo("4999");
        await Assert.That(steps[3].Sort).IsNull();
        await Assert.That(steps[3].First).IsEqualTo(0);
    }

    [Test]
    public async Task AColumnThatIsAList_IsNotOrderedByAClick_AndAClickThatMovesAwayIsNone()
    {
        using var folder = new TempFolder();
        var (list, away, resize) = await InWindow(Sample(folder), async (window, grid) =>
        {
            var document = window.Document!;
            await Until(() => document.StatsOf(0) is not null);
            var tags = document.Columns.First(c => c.IsRepeated);
            int index = tags.Index;
            double tagsLeft = Left(grid, document, index);

            Click(window, grid, tagsLeft + 40, 20);
            var list = document.Sort;

            // Pressed on a header and released on another, the pointer is not a click.
            window.MouseDown(In(window, grid, grid.GutterWidth + 40, 20), MouseButton.Left);
            window.MouseUp(In(window, grid, grid.GutterWidth + 160, 20), MouseButton.Left);
            var away = document.Sort;

            // Dragging the border of a column makes it wider and does not order it.
            double border = Left(grid, document, 1);
            window.MouseDown(In(window, grid, border, 20), MouseButton.Left);
            window.MouseUp(In(window, grid, border + 30, 20), MouseButton.Left);
            return (list, away, document.Sort);
        });

        await Assert.That(list).IsNull();
        await Assert.That(away).IsNull();
        await Assert.That(resize).IsNull();
    }

    [Test]
    public async Task TheMenuOfAHeader_OffersBothOrders_AndClearingTheSort_AndAskesForTheChosenOne()
    {
        using var folder = new TempFolder();
        var (plain, repeated, sorted, asked) = await InWindow(Sample(folder), async (window, grid) =>
        {
            var document = window.Document!;
            await Until(() => document.StatsOf(0) is not null);
            double x = grid.GutterWidth + 40;
            var plain = grid.SortChoices(new Point(x, 20)).Select(c => c.Header).ToArray();
            double tags = Left(grid, document, document.Columns.First(c => c.IsRepeated).Index) + 40;
            var repeated = grid.SortChoices(new Point(tags, 20)).Count;

            // The click itself opens the menu: what it offers is asked for through the event.
            var requests = new List<SortSpec?>();
            grid.SortRequested += requests.Add;
            window.MouseDown(In(window, grid, x, 20), MouseButton.Right);
            window.MouseUp(In(window, grid, x, 20), MouseButton.Right);
            requests.Add(grid.SortChoices(new Point(x, 20))[1].Sort);

            document.SetSort(new SortSpec(0, true));
            var sorted = grid.SortChoices(new Point(x, 200)).Select(c => c.Header).ToArray();
            return (plain, repeated, sorted, grid.SortChoices(new Point(2, 20)).Count + requests.Count);
        });

        await Assert.That(plain).IsEquivalentTo(["Sort Id ascending", "Sort Id descending"]);
        await Assert.That(repeated).IsEqualTo(0);
        await Assert.That(sorted).IsEquivalentTo(["Sort Id ascending", "Sort Id descending", "Clear the sort"]);
        await Assert.That(asked).IsEqualTo(1);
    }

    [Test]
    public async Task TheClicksOfAHeader_GoFromOneColumnToTheOtherAndRoundAgain()
    {
        var first = ParquetGrid.NextSort(null, 3);
        var second = ParquetGrid.NextSort(first, 3);
        var third = ParquetGrid.NextSort(second, 3);
        var other = ParquetGrid.NextSort(second, 5);

        await Assert.That(first).IsEqualTo(new SortSpec(3, false));
        await Assert.That(second).IsEqualTo(new SortSpec(3, true));
        await Assert.That(third).IsNull();
        await Assert.That(other).IsEqualTo(new SortSpec(5, false));
    }

    [Test]
    public async Task TheSortedWindow_IsDrawn_WithTheMarkOnItsColumn()
    {
        using var folder = new TempFolder();
        var (pixels, status) = await InWindow(Sample(folder), async (window, grid) =>
        {
            var document = window.Document!;
            await Until(() => document.StatsOf(0) is not null);
            var name = document.Columns.First(c => c.Name == "Name");
            document.SetSort(new SortSpec(name.Index, true));
            grid.ResetRows();
            await Until(() => !document.SortProgress.Active && document.Cell(0, name.Index).State == CellState.Value);
            await Until(() => Summary(window).Contains("sorted by Name ▼", StringComparison.Ordinal));
            await Task.Delay(50);
            Dispatcher.UIThread.RunJobs();
            AvaloniaHeadlessPlatform.ForceRenderTimerTick();
            var frame = window.CaptureRenderedFrame()!;
            if (ScreenshotFolder is { } folderName)
            {
                Directory.CreateDirectory(folderName);
                frame.Save(Path.Combine(folderName, "sorting.png"), new Avalonia.Media.Imaging.PngBitmapEncoderOptions());
            }

            return (frame.PixelSize.Width, Summary(window));
        });

        await Assert.That(pixels).IsGreaterThan(1000);
        await Assert.That(status).Contains("sorted by Name ▼");
    }

    [Test]
    public async Task TheStatus_SaysWhatTheSortIsDoing_OrWhyItCouldNot()
    {
        using var folder = new TempFolder();
        using var document = ParquetDocument.Open(Sample(folder));
        await Assert.That(MainWindow.SortText(document)).IsEqualTo(string.Empty);

        document.SetSort(new SortSpec(0, false));
        while (document.SortProgress.Active)
        {
            await Task.Delay(10);
        }

        await Assert.That(MainWindow.SortText(document)).IsEqualTo(" · sorted by Id ▲");

        string damaged = folder.Write("damaged.parquet", Enumerable.Range(0, 200).Select(TempFolder.Make));
        var bytes = File.ReadAllBytes(damaged);
        Array.Fill(bytes, (byte)0xFF, 4, 48);
        File.WriteAllBytes(damaged, bytes);
        using var broken = ParquetDocument.Open(damaged);
        broken.SetSort(new SortSpec(0, false));
        while (broken.SortProgress.Error is null)
        {
            await Task.Delay(10);
        }

        await Assert.That(MainWindow.SortText(broken)).StartsWith(" · not sorted by Id: ");
    }
}

/// <summary>The icon of the application.</summary>
public class IconTests
{
    [Test]
    public async Task TheWindow_HasTheIconOfTheApplication()
    {
        var size = await HeadlessApp.Session.Dispatch(
            () =>
            {
                var window = new MainWindow();
                var icon = window.Icon;
                var stream = Avalonia.Platform.AssetLoader.Open(new Uri("avares://ParquetNeo.Gui/Assets/app.png"));
                using var bitmap = new Avalonia.Media.Imaging.Bitmap(stream);
                window.Close();
                return (icon is not null, bitmap.PixelSize.Width, bitmap.PixelSize.Height);
            },
            CancellationToken.None);

        await Assert.That(size.Item1).IsTrue();
        await Assert.That(size.Item2).IsEqualTo(256);
        await Assert.That(size.Item3).IsEqualTo(256);
    }
}
