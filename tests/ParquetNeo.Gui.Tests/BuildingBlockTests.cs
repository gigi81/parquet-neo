using ParquetNeo.Compression;
using ParquetNeo.Compression.Lz4;
using ParquetNeo.Gui.Data;
using ParquetNeo.Metadata;
using ColumnChunk = ParquetNeo.Gui.Data.ColumnChunk;
using ParquetNeo.Schema;

namespace ParquetNeo.Gui.Tests;

/// <summary>The parts of the viewer that have no screen: the cache, the chunks, the text of the values, and the statistics.</summary>
public class BuildingBlockTests
{
    private static ColumnChunk Chunk(int rows)
    {
        var format = ValueFormat.For(new PrimitiveNode("x", PhysicalType.Int64, FieldRepetitionType.Required));
        return new ColumnChunk(new Int64Values(new long[rows], format), null, null, rows, 0, 0);
    }

    private static readonly IReadOnlySet<ChunkKey> NoneWanted = new HashSet<ChunkKey>();

    [Test]
    public async Task TheCache_KeepsTheChunksUnderItsBudget_LettingGoOfTheOnesUsedLeastRecently()
    {
        long one = Chunk(100).SizeBytes;
        var cache = new ChunkCache(one * 2 + 10);
        var a = new ChunkKey(0, 0);
        var b = new ChunkKey(1, 0);
        var c = new ChunkKey(2, 0);

        cache.Add(a, Chunk(100), NoneWanted);
        cache.Add(b, Chunk(100), NoneWanted);
        cache.Touch(a);
        cache.Add(c, Chunk(100), NoneWanted);

        await Assert.That(cache.Contains(a)).IsTrue();
        await Assert.That(cache.Contains(b)).IsFalse();
        await Assert.That(cache.Contains(c)).IsTrue();
        await Assert.That(cache.Count).IsEqualTo(2);
        await Assert.That(cache.Bytes).IsEqualTo(one * 2);
        await Assert.That(cache.TryGet(a, out var found)).IsTrue();
        await Assert.That(found.Rows).IsEqualTo(100);
        await Assert.That(cache.TryGet(b, out _)).IsFalse();
    }

    [Test]
    public async Task TheCache_NeverLetsGoOfTheChunksThatAreWanted_NorOfTheOneJustAdded()
    {
        var cache = new ChunkCache(1);
        var wanted = new HashSet<ChunkKey> { new(0, 0), new(1, 0) };

        cache.Add(new ChunkKey(0, 0), Chunk(100), wanted);
        cache.Add(new ChunkKey(1, 0), Chunk(100), wanted);
        cache.Add(new ChunkKey(2, 0), Chunk(100), wanted);

        await Assert.That(cache.Contains(new ChunkKey(0, 0))).IsTrue();
        await Assert.That(cache.Contains(new ChunkKey(1, 0))).IsTrue();
        await Assert.That(cache.Contains(new ChunkKey(2, 0))).IsTrue();

        cache.Budget = 1_000_000;
        await Assert.That(cache.Budget).IsEqualTo(1_000_000);
        cache.Add(new ChunkKey(0, 0), Chunk(10), wanted);
        await Assert.That(cache.Count).IsEqualTo(3);

        cache.Clear();
        await Assert.That(cache.Count).IsEqualTo(0);
        await Assert.That(cache.Bytes).IsEqualTo(0);
    }

    [Test]
    public async Task AChunkThatCouldNotBeRead_SaysWhy_InsteadOfAValue()
    {
        var failed = ColumnChunk.Failed("the page is damaged");

        await Assert.That(failed.IsError).IsTrue();
        await Assert.That(failed.Error).IsEqualTo("the page is damaged");
        await Assert.That(failed.Cell(0)).IsEqualTo("⚠ the page is damaged");
        await Assert.That(failed.SizeBytes).IsGreaterThan(0);
        await Assert.That(Chunk(5).Cell(99)).IsEqualTo(string.Empty);
        await Assert.That(Chunk(5).IsError).IsFalse();
    }

    [Test]
    public async Task ALongList_IsCutWithAnEllipsis()
    {
        using var folder = new TempFolder();
        string path = folder.Write("wide.parquet", Enumerable.Range(0, 3).Select(i => new Wide { Id = i, Words = Enumerable.Range(0, 60).Select(w => $"word-number-{w:000}").ToList() }));
        using var document = ParquetDocument.Open(path);
        int words = document.Columns.First(c => c.Name == "Words[]").Index;

        document.Request(0, 2, words, words);
        for (int attempt = 0; attempt < 400 && document.Cell(0, words).State == CellState.Loading; attempt++)
        {
            await Task.Delay(10);
        }

        string text = document.Cell(0, words).Text!;
        await Assert.That(text.Length).IsLessThanOrEqualTo(ValueFormat.CellChars + 1);
        await Assert.That(text).EndsWith("…");
        await Assert.That(document.FullText(0, words)!.Length).IsGreaterThan(ValueFormat.CellChars + 1);
        await Assert.That(document.FullText(0, words)).EndsWith("]");
    }

    [Test]
    public async Task ATimestampInInt96_IsShownAsAMoment()
    {
        using var folder = new TempFolder();
        using var document = ParquetDocument.Open(folder.WriteInt96("int96.parquet"));
        int legacy = document.Columns.First(c => c.Name == "legacy").Index;

        document.Request(0, 3, 0, legacy);
        Cell first = default;
        for (int attempt = 0; attempt < 400 && (first = document.Cell(0, legacy)).State == CellState.Loading; attempt++)
        {
            await Task.Delay(10);
        }

        await Assert.That(document.Columns[legacy].TypeText).IsEqualTo("INT96 · TIMESTAMP(INT96)");
        await Assert.That(first.Text).IsEqualTo("2020-01-01 00:00:00.123456");
        await Assert.That(document.Cell(1, legacy).State).IsEqualTo(CellState.Null);
        await Assert.That(document.Cell(2, legacy).Text).IsEqualTo("1970-01-01 00:00:00.000000");
        await Assert.That(document.Cell(3, legacy).Text).IsEqualTo("2030-06-15 12:30:45.000000");
    }

    [Test]
    public async Task AFileWithNoStatistics_HasNoBoundsAndNoNullCount_AndSaysSo()
    {
        using var folder = new TempFolder();
        string path = folder.Write("plain.parquet", Enumerable.Range(0, 50).Select(TempFolder.Make), 25, writer: new ParquetWriterOptions { StatisticsEnabled = false });
        using var document = ParquetDocument.Open(path);

        ColumnStats? stats = null;
        for (int attempt = 0; attempt < 400 && (stats = document.StatsOf(0)) is null; attempt++)
        {
            await Task.Delay(10);
        }

        await Assert.That(stats!.Min).IsNull();
        await Assert.That(stats.Max).IsNull();
        await Assert.That(stats.NullCount).IsNull();
        await Assert.That(stats.GroupsWithStatistics).IsEqualTo(0);
        await Assert.That(stats.Describe(document.Columns[0])).Contains("min: —");
        await Assert.That(stats.Describe(document.Columns[0])).Contains("statistics in 0 of 2 row groups");
        await Assert.That(ColumnStats.Unavailable.Entries).IsEqualTo(0);
    }

    [Test]
    public async Task TheCodecAndTheEncodingsOfAColumn_AreNamed_AndEveryEncodingCanBeRead()
    {
        using var folder = new TempFolder();
        var options = new ParquetWriterOptions
        {
            Compression = CompressionCodec.Lz4Raw,
            Codecs = new CodecRegistry().AddLz4Raw(),
            ColumnEncodings = new Dictionary<string, ParquetEncoding>
            {
                ["Id"] = ParquetEncoding.DeltaBinaryPacked,
                ["Text"] = ParquetEncoding.DeltaByteArray,
                ["Word"] = ParquetEncoding.DeltaLengthByteArray,
                ["Value"] = ParquetEncoding.ByteStreamSplit,
            },
            DictionaryEnabled = false,
        };
        string path = folder.Write(
            "encoded.parquet",
            Enumerable.Range(0, 400).Select(i => new Encoded { Id = i * 3, Text = $"text-{i / 10}-{i}", Word = new string('w', i % 13), Value = i / 7.0 }),
            200,
            writer: options);
        using var document = ParquetDocument.Open(path);

        var encodings = new List<string>();
        foreach (var column in document.Columns)
        {
            ColumnStats? stats = null;
            for (int attempt = 0; attempt < 400 && (stats = document.StatsOf(column.Index)) is null; attempt++)
            {
                await Task.Delay(10);
            }

            await Assert.That(stats!.Codecs).IsEqualTo("LZ4_RAW");
            encodings.Add(stats.Encodings);
        }

        await Assert.That(encodings).IsEquivalentTo(new[] { "DELTA", "DELTA_BYTES", "DELTA_LEN", "BYTE_SPLIT" });

        document.Request(0, 0, 0, 3);
        for (int attempt = 0; attempt < 400 && document.Loading > 0; attempt++)
        {
            await Task.Delay(10);
        }

        await Assert.That(document.Cell(5, 0).Text).IsEqualTo("15");
        await Assert.That(document.Cell(5, 1).Text).IsEqualTo("text-0-5");
        await Assert.That(document.Cell(5, 2).Text).IsEqualTo("wwwww");
        await Assert.That(document.Cell(7, 3).Text).IsEqualTo("1");
    }

    [Test]
    public async Task TheMetadataOfAFile_IsThereToBeShown()
    {
        using var folder = new TempFolder();
        var options = new ParquetWriterOptions { CreatedBy = "gui-tests 1.0", KeyValueMetadata = new Dictionary<string, string> { ["origin"] = "a test" } };
        using var document = ParquetDocument.Open(folder.Write("meta.parquet", Enumerable.Range(0, 5).Select(TempFolder.Make), writer: options));

        await Assert.That(document.CreatedBy).IsEqualTo("gui-tests 1.0");
        await Assert.That(document.FormatVersion).IsGreaterThan(0);
        await Assert.That(document.GetKeyValueMetadata().Single()).IsEqualTo(("origin", (string?)"a test"));
        document.CacheBudget = 12345;
        await Assert.That(document.CacheBudget).IsEqualTo(12345);
    }

    [Test]
    public async Task APageThatIsDamaged_IsACellThatSaysSo_AndTheRestOfTheFileIsStillThere()
    {
        using var folder = new TempFolder();
        string path = folder.Write("damaged.parquet", Enumerable.Range(0, 200).Select(TempFolder.Make), 100);
        var bytes = File.ReadAllBytes(path);

        // The first column chunk starts right after the first four bytes of the file: its page header is garbage now.
        Array.Fill(bytes, (byte)0xFF, 4, 48);
        File.WriteAllBytes(path, bytes);
        using var document = ParquetDocument.Open(path);
        int id = document.Columns.First(c => c.Name == "Id").Index;
        int name = document.Columns.First(c => c.Name == "Name").Index;

        document.Request(0, 0, id, name);
        for (int attempt = 0; attempt < 400 && document.Loading > 0; attempt++)
        {
            await Task.Delay(10);
        }

        await Assert.That(document.Cell(0, id).State).IsEqualTo(CellState.Error);
        await Assert.That(document.Cell(0, id).Text).StartsWith("⚠");
        await Assert.That(document.Cell(1, name).State).IsEqualTo(CellState.Value);
    }

    [Test]
    public async Task AFileWithNoRows_OpensAndShowsNothing()
    {
        using var folder = new TempFolder();
        using var document = ParquetDocument.Open(folder.Write("empty.parquet", Array.Empty<Item>()));

        document.Request(0, 10, 0, 3);

        await Assert.That(document.RowCount).IsEqualTo(0);
        await Assert.That(document.Columns.Count).IsGreaterThan(0);
        await Assert.That(document.Cell(0, 0).State).IsEqualTo(CellState.None);
        await Assert.That(document.Loading).IsEqualTo(0);
    }

    [Test]
    public async Task AClosedDocument_IgnoresWhatIsAskedOfIt()
    {
        using var folder = new TempFolder();
        var document = ParquetDocument.Open(folder.Write("closed.parquet", Enumerable.Range(0, 50).Select(TempFolder.Make)));
        document.Dispose();

        document.Request(0, 10, 0, 3);
        document.Dispose();

        await Assert.That(document.Cell(0, 0).State).IsEqualTo(CellState.Loading);
        await Assert.That(document.Loading).IsEqualTo(0);
    }

    [Test]
    public async Task JsonEnumAndBson_AreNamedByWhatTheyAre_AndTimesByTheirUnit()
    {
        static string Describe(PhysicalType type, LogicalType logical) => ValueFormat.For(new PrimitiveNode("x", type, FieldRepetitionType.Required, logical)).Describe();

        await Assert.That(Describe(PhysicalType.ByteArray, LogicalType.Json)).IsEqualTo("BYTES · JSON");
        await Assert.That(Describe(PhysicalType.ByteArray, LogicalType.Enum)).IsEqualTo("BYTES · ENUM");
        await Assert.That(Describe(PhysicalType.ByteArray, LogicalType.Bson)).IsEqualTo("BYTES · BSON");
        await Assert.That(Describe(PhysicalType.Int32, LogicalType.Time(false, TimeUnit.Millis))).IsEqualTo("INT32 · TIME(ms)");
        await Assert.That(Describe(PhysicalType.Int64, LogicalType.Time(true, TimeUnit.Nanos))).IsEqualTo("INT64 · TIME(ns, UTC)");
    }

    [Test]
    public async Task AnInt96_ALongText_AndAnEmptyBinary_AreShownAsTheyShouldBe()
    {
        var int96 = ValueFormat.For(new PrimitiveNode("t", PhysicalType.Int96, FieldRepetitionType.Required));
        var binary = ValueFormat.For(new PrimitiveNode("b", PhysicalType.ByteArray, FieldRepetitionType.Required));
        var text = ValueFormat.For(new PrimitiveNode("s", PhysicalType.ByteArray, FieldRepetitionType.Required, LogicalType.String));

        await Assert.That(int96.Format(new DateTime(2024, 5, 6, 7, 8, 9, DateTimeKind.Utc).Ticks)).IsEqualTo("2024-05-06 07:08:09.000000");
        await Assert.That(int96.Format(-5L)).IsEqualTo("-5");
        await Assert.That(binary.Format(ReadOnlySpan<byte>.Empty)).IsEqualTo(string.Empty);
        await Assert.That(text.Format(new byte[5000].Select(_ => (byte)'a').ToArray(), 100_000)).EndsWith("…");
        await Assert.That(ColumnStats.Compare(int96, "left", "right")).IsEqualTo(0);
    }
}
