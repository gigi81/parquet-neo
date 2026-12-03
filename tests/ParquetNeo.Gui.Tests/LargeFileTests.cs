using System.Diagnostics;
using ParquetNeo.Gui.Data;

namespace ParquetNeo.Gui.Tests;

/// <summary>A file of millions of rows: it opens at once, and only what is looked at is read and kept.</summary>
public class LargeFileTests
{
    private const int Rows = 2_000_000;
    private const int GroupSize = 250_000;

    private static async Task<Cell> Read(ParquetDocument document, long row, int column)
    {
        document.Request(row, row + 40, column, column);
        for (int attempt = 0; attempt < 3000; attempt++)
        {
            var cell = document.Cell(row, column);
            if (cell.State != CellState.Loading)
            {
                return cell;
            }

            await Task.Delay(5);
        }

        throw new TimeoutException($"The cell ({row}, {column}) was not read.");
    }

    [Test]
    public async Task AFileOfMillionsOfRows_OpensAtOnce_AndReadsOnlyWhatIsLookedAt()
    {
        using var folder = new TempFolder();
        string path = folder.Write("large.parquet", Enumerable.Range(0, Rows).Select(TempFolder.Make), GroupSize, CompressionCodec.Uncompressed);
        long fileSize = new FileInfo(path).Length;

        long before = GC.GetTotalMemory(forceFullCollection: true);
        var opened = Stopwatch.StartNew();
        using var document = ParquetDocument.Open(path);
        opened.Stop();
        int name = document.Columns.First(c => c.Name == "Name").Index;
        int id = document.Columns.First(c => c.Name == "Id").Index;

        var far = Stopwatch.StartNew();
        var cell = await Read(document, Rows - 5, id);
        far.Stop();
        var text = Stopwatch.StartNew();
        var named = await Read(document, 1_234_567, name);
        text.Stop();
        long used = GC.GetTotalMemory(forceFullCollection: false) - before;

        Console.WriteLine($"file {fileSize / 1024.0 / 1024.0:0.0} MB, {Rows:N0} rows, {document.RowGroupCount} row groups");
        Console.WriteLine($"open {opened.ElapsedMilliseconds} ms; the last rows of a column of numbers {far.ElapsedMilliseconds} ms; a row in the middle of a column of text {text.ElapsedMilliseconds} ms");
        Console.WriteLine($"memory used {used / 1024.0 / 1024.0:0.0} MB, cache {document.CacheBytes / 1024.0 / 1024.0:0.0} MB");

        await Assert.That(cell.Text).IsEqualTo((Rows - 5).ToString());
        await Assert.That(named.Text).IsEqualTo("name-1234567");
        await Assert.That(opened.ElapsedMilliseconds).IsLessThan(1000);
        await Assert.That(document.CacheBytes).IsLessThan(fileSize / 2);
    }
}
