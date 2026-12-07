using ParquetNeo.Gui.Data;

namespace ParquetNeo.Gui.Tests;

/// <summary>An opened file: its columns and statistics from the footer, and its cells, read when they are asked for.</summary>
public class DocumentTests
{
    private const int Rows = 450;

    private static string Sample(TempFolder folder, int rows = Rows, int groupSize = 100) =>
        folder.Write("sample.parquet", Enumerable.Range(0, rows).Select(TempFolder.Make), groupSize);

    /// <summary>Asks for the cells in view and waits until none of them is being read.</summary>
    private static async Task<Cell> Read(ParquetDocument document, long row, int column)
    {
        document.Request(row, row, column, column);
        for (int attempt = 0; attempt < 400; attempt++)
        {
            var cell = document.Cell(row, column);
            if (cell.State != CellState.Loading)
            {
                return cell;
            }

            await Task.Delay(10);
        }

        throw new TimeoutException($"The cell ({row}, {column}) was not read.");
    }

    private static int ColumnOf(ParquetDocument document, string name) => document.Columns.First(c => c.Name == name).Index;

    [Test]
    public async Task Opening_ReadsTheFooter_AndKnowsTheRowsAndTheColumns()
    {
        using var folder = new TempFolder();
        using var document = ParquetDocument.Open(Sample(folder));

        await Assert.That(document.RowCount).IsEqualTo(Rows);
        await Assert.That(document.RowGroupCount).IsEqualTo(5);
        await Assert.That(document.Columns.Select(c => c.Name)).Contains("Id");
        await Assert.That(document.Columns.Select(c => c.Name)).Contains("Where.City");
        await Assert.That(document.Columns.Select(c => c.Name)).Contains("Tags[]");
        await Assert.That(document.CacheBytes).IsEqualTo(0);
        await Assert.That(document.Cell(0, 0).State).IsEqualTo(CellState.Loading);
    }

    [Test]
    public async Task ACell_IsTheValueOfItsRow_WhateverTheTypeOfItsColumn()
    {
        using var folder = new TempFolder();
        using var document = ParquetDocument.Open(Sample(folder));
        int row = 206;
        var expected = TempFolder.Make(row);

        await Assert.That((await Read(document, row, ColumnOf(document, "Id"))).Text).IsEqualTo("206");
        await Assert.That((await Read(document, row, ColumnOf(document, "Name"))).Text).IsEqualTo("name-206");
        await Assert.That((await Read(document, row, ColumnOf(document, "Score"))).Text).IsEqualTo("51.5");
        await Assert.That((await Read(document, row, ColumnOf(document, "Ratio"))).Text).IsEqualTo("25.75");
        await Assert.That((await Read(document, row, ColumnOf(document, "Flag"))).Text).IsEqualTo("true");
        await Assert.That((await Read(document, row, ColumnOf(document, "Maybe"))).Text).IsEqualTo("618");
        await Assert.That((await Read(document, row, ColumnOf(document, "Day"))).Text).IsEqualTo(expected.Day.ToString("yyyy-MM-dd"));
        await Assert.That((await Read(document, row, ColumnOf(document, "Key"))).Text).IsEqualTo(expected.Key.ToString());
        await Assert.That((await Read(document, row, ColumnOf(document, "Unsigned"))).Text).IsEqualTo(expected.Unsigned.ToString());
        await Assert.That((await Read(document, row, ColumnOf(document, "Price"))).Text).IsEqualTo("206.2500");
        await Assert.That((await Read(document, row, ColumnOf(document, "Where.City"))).Text).IsEqualTo("city-6");
        await Assert.That((await Read(document, row, ColumnOf(document, "Where.Zip"))).Text).IsEqualTo("10206");
        await Assert.That((await Read(document, row, ColumnOf(document, "When"))).Text).StartsWith("2024-03-01 12:03:26");
        await Assert.That((await Read(document, row, ColumnOf(document, "Clock"))).Text).StartsWith("01:05:29");
    }

    [Test]
    public async Task ANull_IsANull_AndAListIsItsValuesBetweenBrackets()
    {
        using var folder = new TempFolder();
        using var document = ParquetDocument.Open(Sample(folder));

        await Assert.That((await Read(document, 7, ColumnOf(document, "Name"))).State).IsEqualTo(CellState.Null);
        await Assert.That((await Read(document, 5, ColumnOf(document, "Maybe"))).State).IsEqualTo(CellState.Null);
        await Assert.That((await Read(document, 6, ColumnOf(document, "Where.City"))).State).IsEqualTo(CellState.Null);

        int tags = ColumnOf(document, "Tags[]");
        await Assert.That((await Read(document, 4, tags)).State).IsEqualTo(CellState.Null);
        await Assert.That((await Read(document, 5, tags)).Text).IsEqualTo("[50]");
        await Assert.That((await Read(document, 7, tags)).Text).IsEqualTo("[70, 71, 72]");
    }

    [Test]
    public async Task Binary_IsShownAsHex_AndTextThatIsNotAnnotatedIsShownAsText()
    {
        using var folder = new TempFolder();
        using var document = ParquetDocument.Open(Sample(folder));
        int blob = ColumnOf(document, "Blob");

        await Assert.That((await Read(document, 3, blob)).Text).IsEqualTo("0xDEADBEEF");
        await Assert.That((await Read(document, 4, blob)).State).IsEqualTo(CellState.Null);
    }

    [Test]
    public async Task EveryRowOfEveryGroup_IsFoundAtItsPlace()
    {
        using var folder = new TempFolder();
        using var document = ParquetDocument.Open(Sample(folder));
        int id = ColumnOf(document, "Id");

        foreach (long row in new long[] { 0, 99, 100, 101, 199, 200, 299, 300, 399, 400, 449 })
        {
            await Assert.That((await Read(document, row, id)).Text).IsEqualTo(row.ToString());
        }

        await Assert.That(document.Cell(Rows, id).State).IsEqualTo(CellState.None);
        await Assert.That(document.Cell(-1, id).State).IsEqualTo(CellState.None);
        await Assert.That(document.GroupOf(0)).IsEqualTo(0);
        await Assert.That(document.GroupOf(100)).IsEqualTo(1);
        await Assert.That(document.GroupOf(449)).IsEqualTo(4);
    }

    [Test]
    public async Task OnlyTheColumnsAndRowGroupsThatAreAskedFor_AreRead()
    {
        using var folder = new TempFolder();
        using var document = ParquetDocument.Open(Sample(folder));
        int id = ColumnOf(document, "Id");

        await Read(document, 250, id);

        await Assert.That(document.Cell(250, id).State).IsEqualTo(CellState.Value);
        await Assert.That(document.Cell(250, ColumnOf(document, "Name")).State).IsEqualTo(CellState.Loading);
        await Assert.That(document.Cell(10, id).State).IsEqualTo(CellState.Loading);
    }

    [Test]
    public async Task TheCache_StaysUnderItsBudget_ExceptForWhatIsOnTheScreen()
    {
        using var folder = new TempFolder();
        using var document = ParquetDocument.Open(Sample(folder, rows: 2000, groupSize: 500), cacheBytes: 1);
        int id = ColumnOf(document, "Id");

        foreach (long row in new long[] { 0, 600, 1200, 1800 })
        {
            await Read(document, row, id);
        }

        // With no room at all, only the chunk that was asked for last is kept.
        await Assert.That(document.Cell(1800, id).State).IsEqualTo(CellState.Value);
        await Assert.That(document.Cell(0, id).State).IsEqualTo(CellState.Loading);
        await Assert.That(document.CacheBytes).IsLessThan(64 * 1024);
    }

    [Test]
    public async Task TheStatistics_AreWorkedOutFromTheFooter_OverAllTheRowGroups()
    {
        using var folder = new TempFolder();
        using var document = ParquetDocument.Open(Sample(folder));
        int id = ColumnOf(document, "Id");

        ColumnStats? stats = null;
        for (int attempt = 0; attempt < 400 && (stats = document.StatsOf(id)) is null; attempt++)
        {
            await Task.Delay(10);
        }

        await Assert.That(stats).IsNotNull();
        await Assert.That(stats!.Min).IsEqualTo("0");
        await Assert.That(stats.Max).IsEqualTo("449");
        await Assert.That(stats.NullCount).IsEqualTo(0L);
        await Assert.That(stats.Entries).IsEqualTo(Rows);
        await Assert.That(stats.Groups).IsEqualTo(5);
        await Assert.That(stats.GroupsWithStatistics).IsEqualTo(5);
        await Assert.That(stats.CompressedBytes).IsGreaterThan(0);
    }

    [Test]
    public async Task TheNullsOfAColumn_AreCountedOverTheRowGroups()
    {
        using var folder = new TempFolder();
        using var document = ParquetDocument.Open(Sample(folder));
        int name = ColumnOf(document, "Name");

        ColumnStats? stats = null;
        for (int attempt = 0; attempt < 400 && (stats = document.StatsOf(name)) is null; attempt++)
        {
            await Task.Delay(10);
        }

        // Every seventh row of 450 is null: 0, 7, ..., 448.
        await Assert.That(stats!.NullCount).IsEqualTo(Enumerable.Range(0, Rows).Count(i => i % 7 == 0));
        await Assert.That(stats.Min).IsEqualTo("name-1");
    }

    [Test]
    public async Task TheGroupsThatOnlyMakeAListOrAMap_AreLeftOutOfTheNamesOfTheColumns()
    {
        using var folder = new TempFolder();
        string path = folder.Write(
            "nested.parquet",
            Enumerable.Range(0, 30).Select(i => new Nested
            {
                Id = i,
                Props = i % 3 == 0 ? null : new Dictionary<string, int> { ["a"] = i, ["b"] = i * 2 },
                Places = i % 4 == 0 ? null : [new Address { City = $"c{i}", Zip = i }],
            }),
            10);
        using var document = ParquetDocument.Open(path);

        await Assert.That(document.Columns.Select(c => c.Name)).IsEquivalentTo(new[] { "Id", "Props{}.key", "Props{}.value", "Places[].City", "Places[].Zip" });
        await Assert.That((await Read(document, 4, ColumnOf(document, "Props{}.key"))).Text).IsEqualTo("[a, b]");
        await Assert.That((await Read(document, 4, ColumnOf(document, "Props{}.value"))).Text).IsEqualTo("[4, 8]");
        await Assert.That((await Read(document, 3, ColumnOf(document, "Props{}.key"))).State).IsEqualTo(CellState.Null);
        await Assert.That((await Read(document, 5, ColumnOf(document, "Places[].City"))).Text).IsEqualTo("[c5]");
    }

    [Test]
    public async Task ARowGroupWithNoRows_IsSkippedOver()
    {
        // Row groups of 3, 0 and 2 rows start at 0, 3 and 3, and the rows end at 5.
        long[] starts = [0, 3, 3, 5];

        await Assert.That(ParquetDocument.GroupOf(starts, 0)).IsEqualTo(0);
        await Assert.That(ParquetDocument.GroupOf(starts, 2)).IsEqualTo(0);
        await Assert.That(ParquetDocument.GroupOf(starts, 3)).IsEqualTo(2);
        await Assert.That(ParquetDocument.GroupOf(starts, 4)).IsEqualTo(2);
    }

    /// <summary>The file can be taken exclusively (to be deleted, or replaced) as soon as the document is disposed, which Windows needs.</summary>
    private static void AssertFileIsFree(string path)
    {
        using var stream = new FileStream(path, FileMode.Open, FileAccess.ReadWrite, FileShare.None);
    }

    [Test]
    public async Task ADocumentThatIsDisposed_HasLetGoOfItsFile_WhateverItsWorkersWereDoing()
    {
        using var folder = new TempFolder();
        string path = Sample(folder, rows: 300_000, groupSize: 50_000);

        int free = 0;
        for (int round = 0; round < 12; round++)
        {
            // Reading cells, scanning for a filter, ordering: the three kinds of workers, each with a reader of its own, are going when it is disposed.
            var document = ParquetDocument.Open(path);
            document.Request(0, 40, 0, document.Columns.Count - 1);
            if (round % 3 == 1)
            {
                document.SetFilter(new RowFilter([new FilterCondition(document.Columns[1], FilterOperator.Contains, "name-1")]));
            }
            else if (round % 3 == 2)
            {
                document.SetSort(new SortSpec(1, round % 2 == 0));
            }

            await Task.Delay(round % 4);

            // Whether it is awaited or waited for, the file is let go of: without a thread that waits for the workers.
            if (round % 2 == 0)
            {
                await document.DisposeAsync();
            }
            else
            {
                document.Dispose();
            }

            AssertFileIsFree(path);
            free++;
        }

        await Assert.That(free).IsEqualTo(12);
    }

    [Test]
    public async Task ADocumentThatIsDisposed_OpensNoReader_AndAFileThatCannotBeOpenedLeavesNoneCounted()
    {
        using var folder = new TempFolder();
        string path = Sample(folder);
        var document = ParquetDocument.Open(path);

        // The file is gone: the reader of a worker cannot be opened, the cells say so, and the count of readers is as it was (and disposing does not wait for it).
        File.Delete(path);
        var cell = await Read(document, 5, 0);
        await document.DisposeAsync();
        await document.DisposeAsync();

        await Assert.That(cell.State).IsEqualTo(CellState.Error);
        Assert.Throws<OperationCanceledException>(() => document.OpenWorkerReader());
    }
}
