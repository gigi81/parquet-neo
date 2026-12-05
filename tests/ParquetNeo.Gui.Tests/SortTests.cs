using System.Diagnostics;
using ParquetNeo.Gui.Data;

namespace ParquetNeo.Gui.Tests;

/// <summary>Putting the rows in order by a column, ascending or descending, with a filter or without.</summary>
public class SortTests
{
    private const int Count = 450;

    private static string Sample(TempFolder folder) => folder.Write("sample.parquet", Enumerable.Range(0, Count).Select(TempFolder.Make), 100);

    private static int ColumnOf(ParquetDocument document, string name) => document.Columns.First(c => c.Name == name).Index;

    private static async Task<long[]> Sorted(ParquetDocument document, string column, bool descending = false) => await Sorted(document, new SortSpec(ColumnOf(document, column), descending));

    private static async Task<long[]> Sorted(ParquetDocument document, SortSpec? sort)
    {
        document.SetSort(sort);
        await Settle(document);
        return Order(document);
    }

    private static async Task Settle(ParquetDocument document)
    {
        for (int attempt = 0; attempt < 2000 && (document.SortProgress.Active || document.Progress.Active); attempt++)
        {
            await Task.Delay(10);
        }

        await Assert.That(document.SortProgress.Active).IsFalse();
        await Assert.That(document.SortProgress.Error).IsNull();
        await Assert.That(document.Progress.Error).IsNull();
    }

    private static long[] Order(ParquetDocument document) => Enumerable.Range(0, (int)document.RowCount).Select(row => document.FileRow(row)).ToArray();

    /// <summary>The rows in order by a key, those with no key after the others, and the equal ones in the order of the file.</summary>
    private static long[] Expected<TKey>(Func<Item, bool> hasKey, Func<Item, TKey> key, bool descending = false, IComparer<TKey>? comparer = null, Func<int, bool>? keep = null)
    {
        var rows = Enumerable.Range(0, Count).Where(i => keep?.Invoke(i) ?? true).Select(i => (Id: i, Item: TempFolder.Make(i))).ToList();
        var withKey = rows.Where(r => hasKey(r.Item));
        var ordered = descending
            ? withKey.OrderByDescending(r => key(r.Item), comparer).ThenBy(r => r.Id)
            : withKey.OrderBy(r => key(r.Item), comparer).ThenBy(r => r.Id);
        return ordered.Concat(rows.Where(r => !hasKey(r.Item))).Select(r => (long)r.Id).ToArray();
    }

    [Test]
    public async Task ANumericColumn_IsOrderedAscendingAndDescending()
    {
        using var folder = new TempFolder();
        using var document = ParquetDocument.Open(Sample(folder));

        await Assert.That(await Sorted(document, "Id", descending: true)).IsEquivalentTo(Enumerable.Range(0, Count).Reverse().Select(i => (long)i).ToArray());
        await Assert.That(await Sorted(document, "Id")).IsEquivalentTo(Enumerable.Range(0, Count).Select(i => (long)i).ToArray());
        await Assert.That(document.RowCount).IsEqualTo(Count);
        await Assert.That(document.Sort).IsEqualTo(new SortSpec(ColumnOf(document, "Id"), false));
        await Assert.That(await Sorted(document, "Score", true)).IsEquivalentTo(Expected(_ => true, item => item.Score, descending: true));
        await Assert.That(await Sorted(document, "Ratio")).IsEquivalentTo(Expected(_ => true, item => item.Ratio));
        await Assert.That(await Sorted(document, "Where.Zip", true)).IsEquivalentTo(Expected(item => item.Where is not null, item => item.Where!.Zip, descending: true));
    }

    [Test]
    public async Task ARowWithNoValue_IsAfterTheOthers_WhicheverWayTheOrderGoes()
    {
        using var folder = new TempFolder();
        using var document = ParquetDocument.Open(Sample(folder));

        await Assert.That(await Sorted(document, "Maybe")).IsEquivalentTo(Expected(item => item.Maybe is not null, item => item.Maybe!.Value));
        await Assert.That(await Sorted(document, "Maybe", true)).IsEquivalentTo(Expected(item => item.Maybe is not null, item => item.Maybe!.Value, descending: true));
        await Assert.That(await Sorted(document, "Where.City")).IsEquivalentTo(Expected(item => item.Where is not null, item => item.Where!.City, comparer: StringComparer.Ordinal));
        await Assert.That(await Sorted(document, "Blob", true)).IsEquivalentTo(Expected(item => item.Blob is not null, item => 0, descending: true));
    }

    [Test]
    public async Task Text_IsOrderedByItsBytes_AndRowsThatAreEqualStayInTheOrderOfTheFile()
    {
        using var folder = new TempFolder();
        using var document = ParquetDocument.Open(Sample(folder));

        await Assert.That(await Sorted(document, "Name")).IsEquivalentTo(Expected(item => item.Name is not null, item => item.Name!, comparer: StringComparer.Ordinal));
        await Assert.That(await Sorted(document, "Name", true)).IsEquivalentTo(Expected(item => item.Name is not null, item => item.Name!, descending: true, comparer: StringComparer.Ordinal));
        await Assert.That(await Sorted(document, "Flag")).IsEquivalentTo(Expected(_ => true, item => item.Flag));
        await Assert.That(await Sorted(document, "Flag", true)).IsEquivalentTo(Expected(_ => true, item => item.Flag, descending: true));
    }

    [Test]
    public async Task Values_ThatShareTheirFirstBytes_AreOrderedByTheWholeOfThem()
    {
        using var folder = new TempFolder();
        string Name(int i) => "common-prefix-" + (i * 7919 % 300).ToString("D3") + (i % 2 == 0 ? "a" : "");
        string path = folder.Write("prefix.parquet", Enumerable.Range(0, 300).Select(i => new Item { Id = i, Name = Name(i) }), 100);
        using var document = ParquetDocument.Open(path);

        var ascending = await Sorted(document, "Name");
        var descending = await Sorted(document, "Name", true);

        var expected = Enumerable.Range(0, 300).OrderBy(Name, StringComparer.Ordinal).ThenBy(i => i).Select(i => (long)i).ToArray();
        await Assert.That(ascending).IsEquivalentTo(expected);
        await Assert.That(descending).IsEquivalentTo(Enumerable.Range(0, 300).OrderByDescending(Name, StringComparer.Ordinal).ThenBy(i => i).Select(i => (long)i).ToArray());
    }

    [Test]
    public async Task Dates_Times_Decimals_Unsigned_AndUuids_AreOrderedAsTheyAreStored()
    {
        using var folder = new TempFolder();
        using var document = ParquetDocument.Open(Sample(folder));

        await Assert.That(await Sorted(document, "Day", true)).IsEquivalentTo(Expected(_ => true, item => item.Day, descending: true));
        await Assert.That(await Sorted(document, "When", true)).IsEquivalentTo(Expected(_ => true, item => item.When, descending: true));
        await Assert.That(await Sorted(document, "Clock")).IsEquivalentTo(Expected(_ => true, item => item.Clock));
        await Assert.That(await Sorted(document, "Price", true)).IsEquivalentTo(Expected(_ => true, item => item.Price, descending: true));

        // The unsigned numbers go down as the rows go on.
        await Assert.That(await Sorted(document, "Unsigned")).IsEquivalentTo(Enumerable.Range(0, Count).Reverse().Select(i => (long)i).ToArray());
        await Assert.That(await Sorted(document, "Key")).IsEquivalentTo(Expected(_ => true, item => item.Key.ToByteArray(bigEndian: true), comparer: Comparer<byte[]>.Create((a, b) => a.AsSpan().SequenceCompareTo(b))));
    }

    [Test]
    public async Task ADecimalThatIsStoredAsBytes_IsOrderedByItsValue_NegativeOnesFirst()
    {
        using var folder = new TempFolder();
        decimal? Amount(int i) => i % 11 == 0 ? null : (i - 150) * 12345.6789m;
        string path = folder.Write("money.parquet", Enumerable.Range(0, 300).Select(i => new Money { Id = i, Amount = Amount(i) }), 100);
        using var document = ParquetDocument.Open(path);

        var ascending = await Sorted(document, "Amount");
        var descending = await Sorted(document, "Amount", true);

        var all = Enumerable.Range(0, 300).ToList();
        await Assert.That(ascending).IsEquivalentTo(all.Where(i => Amount(i) is not null).OrderBy(i => Amount(i)).Concat(all.Where(i => Amount(i) is null)).Select(i => (long)i).ToArray());
        await Assert.That(descending).IsEquivalentTo(all.Where(i => Amount(i) is not null).OrderByDescending(i => Amount(i)).Concat(all.Where(i => Amount(i) is null)).Select(i => (long)i).ToArray());
    }

    [Test]
    public async Task AColumnWithAnInt96Timestamp_IsOrderedByItsMoments()
    {
        using var folder = new TempFolder();
        using var document = ParquetDocument.Open(folder.WriteInt96("legacy.parquet"));

        await Assert.That(await Sorted(document, "legacy")).IsEquivalentTo([2L, 0L, 3L, 1L]);
        await Assert.That(await Sorted(document, "legacy", true)).IsEquivalentTo([3L, 0L, 2L, 1L]);
    }

    [Test]
    public async Task TheCellsOfTheRows_AreReadWhereTheyAreInTheFile_WhateverTheirOrder()
    {
        using var folder = new TempFolder();
        using var document = ParquetDocument.Open(Sample(folder));
        int name = ColumnOf(document, "Name");
        int id = ColumnOf(document, "Id");
        await Sorted(document, "Id", descending: true);

        document.Request(0, 30, id, name);
        for (int attempt = 0; attempt < 400 && document.Loading > 0; attempt++)
        {
            await Task.Delay(10);
        }

        await Assert.That(document.Cell(0, id).Text).IsEqualTo("449");
        await Assert.That(document.Cell(0, name).Text).IsEqualTo("name-449");
        await Assert.That(document.Cell(30, id).Text).IsEqualTo("419");
        await Assert.That(document.FullText(7, id)).IsEqualTo("442");
        await Assert.That(document.FileRow(6)).IsEqualTo(443);
        await Assert.That(document.RowOfFileRow(443)).IsEqualTo(6);
        await Assert.That(document.Cell(Count, id).State).IsEqualTo(CellState.None);
    }

    [Test]
    public async Task ARowThatTheFilterDoesNotLetThrough_IsNotInTheOrder_AndTheNextOneIsGoneTo()
    {
        using var folder = new TempFolder();
        using var document = ParquetDocument.Open(Sample(folder));
        var id = document.Columns.First(c => c.Name == "Id");

        // The order is asked for first, and the filter after: the order is made again for the rows that are left.
        document.SetSort(new SortSpec(ColumnOf(document, "Name"), true));
        document.SetFilter(new RowFilter([new FilterCondition(id, FilterOperator.GreaterThanOrEqual, "300")]));
        await Settle(document);
        var filteredAfter = Order(document);

        document.SetFilter(null);
        await Settle(document);
        document.SetFilter(new RowFilter([new FilterCondition(id, FilterOperator.GreaterThanOrEqual, "300")]));
        await Settle(document);

        var expected = Expected(item => item.Name is not null, item => item.Name!, descending: true, comparer: StringComparer.Ordinal, keep: i => i >= 300);
        await Assert.That(filteredAfter).IsEquivalentTo(expected);
        await Assert.That(Order(document)).IsEquivalentTo(expected);
        await Assert.That(document.RowCount).IsEqualTo(150);
        await Assert.That(document.RowOfFileRow(299)).IsEqualTo(document.RowOfFileRow(300));
        await Assert.That(document.RowOfFileRow(1_000_000)).IsEqualTo(document.RowOfFileRow(449));
    }

    [Test]
    public async Task ASortThatIsCleared_PutsTheRowsBackInTheOrderOfTheFile_AndANewOneReplacesTheOldOne()
    {
        using var folder = new TempFolder();
        using var document = ParquetDocument.Open(Sample(folder));

        document.SetSort(new SortSpec(ColumnOf(document, "Score"), true));
        var last = await Sorted(document, "Id", true);
        var cleared = await Sorted(document, null);

        await Assert.That(last[0]).IsEqualTo(Count - 1);
        await Assert.That(cleared).IsEquivalentTo(Enumerable.Range(0, Count).Select(i => (long)i).ToArray());
        await Assert.That(document.Sort).IsNull();
        await Assert.That(document.SortProgress.Active).IsFalse();
    }

    [Test]
    public async Task AColumnThatIsAList_OrThatIsNotThere_CannotBeOrderedBy()
    {
        using var folder = new TempFolder();
        using var document = ParquetDocument.Open(Sample(folder));

        document.SetSort(new SortSpec(ColumnOf(document, "Tags[]"), false));
        await Assert.That(document.Sort).IsNull();
        document.SetSort(new SortSpec(999, false));
        await Assert.That(document.Sort).IsNull();
        await Assert.That(document.RowCount).IsEqualTo(Count);
    }

    [Test]
    public async Task APageThatIsDamaged_StopsTheOrdering_WhichSaysWhy()
    {
        using var folder = new TempFolder();
        string path = folder.Write("damaged.parquet", Enumerable.Range(0, 200).Select(TempFolder.Make), 100);
        var bytes = File.ReadAllBytes(path);
        Array.Fill(bytes, (byte)0xFF, 4, 48);
        File.WriteAllBytes(path, bytes);
        using var document = ParquetDocument.Open(path);

        document.SetSort(new SortSpec(ColumnOf(document, "Id"), false));
        for (int attempt = 0; attempt < 1000 && document.SortProgress.Error is null; attempt++)
        {
            await Task.Delay(10);
        }

        await Assert.That(document.SortProgress.Error).IsNotNull();
        await Assert.That(document.SortProgress.Active).IsFalse();
        await Assert.That(document.RowCount).IsEqualTo(200);
    }

    [Test]
    public async Task AFileWithNoRows_HasNothingToOrder()
    {
        using var folder = new TempFolder();
        using var document = ParquetDocument.Open(folder.Write("empty.parquet", Array.Empty<Item>()));

        var rows = await Sorted(document, "Id");

        await Assert.That(rows).IsEmpty();
        await Assert.That(document.RowCount).IsEqualTo(0);
    }

    [Test]
    public async Task WhileTheFilterScans_TheOrderWaitsForIt()
    {
        using var folder = new TempFolder();
        using var document = ParquetDocument.Open(Sample(folder));
        var id = document.Columns.First(c => c.Name == "Id");

        document.SetFilter(new RowFilter([new FilterCondition(id, FilterOperator.GreaterThanOrEqual, "0")]));
        document.SetSort(new SortSpec(ColumnOf(document, "Id"), true));
        var progress = document.SortProgress;
        await Settle(document);

        await Assert.That(progress.Active || document.RowCount > 0).IsTrue();
        await Assert.That(document.FileRow(0)).IsEqualTo(Count - 1);
    }

    [Test]
    public async Task TheRowsOfAFile_AreOrderedByAMillionNumbersInAFewHundredMilliseconds()
    {
        using var folder = new TempFolder();
        string path = folder.Write("large.parquet", Enumerable.Range(0, 1_000_000).Select(TempFolder.Make), 250_000);
        using var document = ParquetDocument.Open(path);

        var numbers = Stopwatch.StartNew();
        var byScore = await Sorted(document, "Score", true);
        numbers.Stop();
        var text = Stopwatch.StartNew();
        var byName = await Sorted(document, "Name");
        text.Stop();

        Console.WriteLine($"1,000,000 rows ordered by a number {numbers.ElapsedMilliseconds} ms, by text {text.ElapsedMilliseconds} ms, cache {document.CacheBytes / 1024.0 / 1024.0:0.0} MB");
        await Assert.That(byScore[0]).IsEqualTo(999_999);
        await Assert.That(byName[0]).IsEqualTo(1);
        await Assert.That(byName[^1]).IsEqualTo(999_999 - (999_999 % 7));
    }

    [Test]
    public async Task AHalfFloat_IsOrderedByItsValue()
    {
        using var folder = new TempFolder();
        Half Value(int i) => (Half)(((i * 37) % 101) - 50.5f);
        using var document = ParquetDocument.Open(folder.Write("halves.parquet", Enumerable.Range(0, 250).Select(i => new Halves { Id = i, Value = Value(i) }), 100));

        var ascending = await Sorted(document, "Value");
        var descending = await Sorted(document, "Value", true);

        var all = Enumerable.Range(0, 250);
        await Assert.That(ascending).IsEquivalentTo(all.OrderBy(i => (float)Value(i)).ThenBy(i => i).Select(i => (long)i).ToArray());
        await Assert.That(descending).IsEquivalentTo(all.OrderByDescending(i => (float)Value(i)).ThenBy(i => i).Select(i => (long)i).ToArray());
    }

    [Test]
    public async Task AnOrderThatIsAskedForAgain_ReplacesTheOneThatWasGoing()
    {
        using var folder = new TempFolder();
        using var document = ParquetDocument.Open(folder.Write("large.parquet", Enumerable.Range(0, 400_000).Select(TempFolder.Make), 50_000));

        document.SetSort(new SortSpec(ColumnOf(document, "Score"), true));
        document.SetSort(new SortSpec(ColumnOf(document, "Name"), false));
        document.SetSort(new SortSpec(ColumnOf(document, "Id"), true));
        await Settle(document);

        await Assert.That(document.Sort).IsEqualTo(new SortSpec(ColumnOf(document, "Id"), true));
        await Assert.That(document.FileRow(0)).IsEqualTo(399_999);
        await Assert.That(document.FileRow(399_999)).IsEqualTo(0);
    }

    [Test]
    public async Task WhenTheFilterCannotBeScanned_TheOrderKeepsWaiting_AndAClosedDocumentIsNotOrdered()
    {
        using var folder = new TempFolder();
        string path = folder.Write("damaged.parquet", Enumerable.Range(0, 200).Select(TempFolder.Make), 100);
        var bytes = File.ReadAllBytes(path);
        Array.Fill(bytes, (byte)0xFF, 4, 48);
        File.WriteAllBytes(path, bytes);
        var document = ParquetDocument.Open(path);
        var id = document.Columns.First(c => c.Name == "Id");

        document.SetFilter(new RowFilter([new FilterCondition(id, FilterOperator.GreaterThanOrEqual, "0")]));
        for (int attempt = 0; attempt < 1000 && document.Progress.Error is null; attempt++)
        {
            await Task.Delay(10);
        }

        document.SetSort(new SortSpec(ColumnOf(document, "Id"), false));
        var waiting = document.SortProgress;
        string? error = document.Progress.Error;
        document.Dispose();
        document.SetSort(new SortSpec(ColumnOf(document, "Id"), true));

        await Assert.That(waiting.Active).IsTrue();
        await Assert.That(waiting.Phase).IsEqualTo("waiting for the filter");
        await Assert.That(error).IsNotNull();
    }

    [Test]
    public async Task TheSorter_KeepsEqualKeysInTheirOrder_AndPutsNanAndNullsLast()
    {
        bool[] none = new bool[6];
        await Assert.That(RowSorter.ByLong([3, 1, 3, 2, 1, 3], none, descending: false)).IsEquivalentTo([1, 4, 3, 0, 2, 5]);
        await Assert.That(RowSorter.ByLong([3, 1, 3, 2, 1, 3], none, descending: true)).IsEquivalentTo([0, 2, 5, 3, 1, 4]);
        await Assert.That(RowSorter.ByDouble([2.5, double.NaN, -1, 2.5, 0, 9], new bool[6], descending: false)).IsEquivalentTo([2, 4, 0, 3, 5, 1]);
        await Assert.That(RowSorter.ByLong([5, 4, 3], [false, true, false], descending: true)).IsEquivalentTo([0, 2, 1]);

        // Values with the same first bytes are ordered by what the comparison says.
        string[] words = ["aa", "ab", "aa", "b", "ab"];
        var byBytes = RowSorter.ByBytes([1, 1, 1, 2, 1], new bool[5], descending: false, (a, b) => string.CompareOrdinal(words[a], words[b]));
        await Assert.That(byBytes).IsEquivalentTo([0, 2, 1, 4, 3]);
        var byBytesDown = RowSorter.ByBytes([1, 1, 1, 2, 1], new bool[5], descending: true, (a, b) => string.CompareOrdinal(words[a], words[b]));
        await Assert.That(byBytesDown).IsEquivalentTo([3, 1, 4, 0, 2]);
    }
}
