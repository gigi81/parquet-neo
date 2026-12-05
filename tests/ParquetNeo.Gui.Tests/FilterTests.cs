using ParquetNeo.Gui.Data;

namespace ParquetNeo.Gui.Tests;

/// <summary>Showing only the rows that hold a filter: the conditions of each type of column, the row groups that are not read, and which rows are shown.</summary>
public class FilterTests
{
    private const int Rows = 450;

    private static string Sample(TempFolder folder) => folder.Write("sample.parquet", Enumerable.Range(0, Rows).Select(TempFolder.Make), 100);

    private static FilterCondition Where(ParquetDocument document, string column, FilterOperator filterOperator, string value = "") =>
        new(document.Columns.First(c => c.Name == column), filterOperator, value);

    /// <summary>Sets a filter, waits for the scan, and says which rows of the file are shown.</summary>
    private static async Task<long[]> Apply(ParquetDocument document, RowFilter? filter)
    {
        document.SetFilter(filter);
        for (int attempt = 0; attempt < 1000 && document.Progress.Active; attempt++)
        {
            await Task.Delay(10);
        }

        await Assert.That(document.Progress.Active).IsFalse();
        await Assert.That(document.Progress.Error).IsNull();
        return Enumerable.Range(0, (int)document.RowCount).Select(row => document.FileRow(row)).ToArray();
    }

    private static Task<long[]> Apply(ParquetDocument document, FilterCondition condition, bool matchCase = false) =>
        Apply(document, new RowFilter([condition], MatchCase: matchCase));

    private static long[] Expected(Func<Item, bool> holds) => Enumerable.Range(0, Rows).Where(i => holds(TempFolder.Make(i))).Select(i => (long)i).ToArray();

    [Test]
    public async Task AnEqualCondition_ShowsTheRowsThatHaveTheValue_AndReadsOnlyTheRowGroupThatCanHaveIt()
    {
        using var folder = new TempFolder();
        using var document = ParquetDocument.Open(Sample(folder));

        var rows = await Apply(document, Where(document, "Id", FilterOperator.EqualTo, "206"));

        await Assert.That(rows).IsEquivalentTo([206L]);
        await Assert.That(document.RowCount).IsEqualTo(1);
        await Assert.That(document.TotalRows).IsEqualTo(Rows);
        await Assert.That(document.Progress.GroupsSkipped).IsEqualTo(4);
        await Assert.That(document.Progress.Groups).IsEqualTo(5);
    }

    [Test]
    public async Task ConditionsAreAll_OrAny_OfThem()
    {
        using var folder = new TempFolder();
        using var document = ParquetDocument.Open(Sample(folder));
        var low = Where(document, "Id", FilterOperator.GreaterThanOrEqual, "150");
        var high = Where(document, "Id", FilterOperator.LessThan, "260");

        var both = await Apply(document, new RowFilter([low, high]));
        await Assert.That(both).IsEquivalentTo(Enumerable.Range(150, 110).Select(i => (long)i).ToArray());
        await Assert.That(document.Progress.GroupsSkipped).IsEqualTo(3);

        var either = await Apply(document, new RowFilter([Where(document, "Id", FilterOperator.EqualTo, "5"), Where(document, "Id", FilterOperator.EqualTo, "400")], MatchAll: false));
        await Assert.That(either).IsEquivalentTo([5L, 400L]);
        await Assert.That(either[0]).IsEqualTo(5);
    }

    [Test]
    public async Task Text_IsComparedWithOrWithoutTheCaseOfLetters()
    {
        using var folder = new TempFolder();
        using var document = ParquetDocument.Open(Sample(folder));

        var anyCase = await Apply(document, Where(document, "Name", FilterOperator.Contains, "NAME-4"));
        await Assert.That(anyCase).IsEquivalentTo(Expected(item => item.Name?.Contains("name-4", StringComparison.Ordinal) == true));
        await Assert.That(anyCase.Length).IsGreaterThan(0);

        var exact = await Apply(document, Where(document, "Name", FilterOperator.Contains, "NAME-4"), matchCase: true);
        await Assert.That(exact).IsEmpty();

        var starts = await Apply(document, Where(document, "Name", FilterOperator.StartsWith, "NAME-12"));
        await Assert.That(starts).IsEquivalentTo(Expected(item => item.Name?.StartsWith("name-12", StringComparison.Ordinal) == true));

        var ends = await Apply(document, Where(document, "Name", FilterOperator.EndsWith, "99"));
        await Assert.That(ends).IsEquivalentTo(Expected(item => item.Name?.EndsWith("99", StringComparison.Ordinal) == true));

        var equal = await Apply(document, Where(document, "Name", FilterOperator.EqualTo, "NAME-8"));
        await Assert.That(equal).IsEquivalentTo([8L]);

        var after = await Apply(document, Where(document, "Name", FilterOperator.GreaterThan, "name-8"), matchCase: true);
        await Assert.That(after).IsEquivalentTo(Expected(item => item.Name is not null && string.CompareOrdinal(item.Name, "name-8") > 0));
    }

    [Test]
    public async Task ANotCondition_IsTheOppositeOfItsCondition_SoNullsHoldIt()
    {
        using var folder = new TempFolder();
        using var document = ParquetDocument.Open(Sample(folder));

        var notEqual = await Apply(document, Where(document, "Name", FilterOperator.NotEqualTo, "name-1"));
        await Assert.That(notEqual).IsEquivalentTo(Expected(item => item.Name != "name-1"));

        var notContain = await Apply(document, Where(document, "Name", FilterOperator.NotContains, "1"));
        await Assert.That(notContain).IsEquivalentTo(Expected(item => item.Name?.Contains('1', StringComparison.Ordinal) != true));

        var nulls = await Apply(document, Where(document, "Name", FilterOperator.IsNull));
        await Assert.That(nulls).IsEquivalentTo(Expected(item => item.Name is null));

        var values = await Apply(document, Where(document, "Name", FilterOperator.IsNotNull));
        await Assert.That(values).IsEquivalentTo(Expected(item => item.Name is not null));
    }

    [Test]
    public async Task Numbers_Dates_Times_Decimals_AndUnsigned_AreComparedAsTheyAreStored()
    {
        using var folder = new TempFolder();
        using var document = ParquetDocument.Open(Sample(folder));

        await Assert.That(await Apply(document, Where(document, "Score", FilterOperator.GreaterThanOrEqual, "100"))).IsEquivalentTo(Expected(item => item.Score >= 100));
        await Assert.That(await Apply(document, Where(document, "Ratio", FilterOperator.LessThan, "0.5"))).IsEquivalentTo(Expected(item => item.Ratio < 0.5f));
        await Assert.That(await Apply(document, Where(document, "Ratio", FilterOperator.EqualTo, "0.125"))).IsEquivalentTo([1L]);
        await Assert.That(await Apply(document, Where(document, "Maybe", FilterOperator.GreaterThan, "1000"))).IsEquivalentTo(Expected(item => item.Maybe > 1000));
        await Assert.That(await Apply(document, Where(document, "Maybe", FilterOperator.LessThanOrEqual, "10.5"))).IsEquivalentTo(Expected(item => item.Maybe <= 10.5));
        await Assert.That(await Apply(document, Where(document, "Flag", FilterOperator.EqualTo, "true"))).IsEquivalentTo(Expected(item => item.Flag));
        await Assert.That(await Apply(document, Where(document, "Flag", FilterOperator.NotEqualTo, "yes"))).IsEquivalentTo(Expected(item => !item.Flag));
        await Assert.That(await Apply(document, Where(document, "Day", FilterOperator.GreaterThanOrEqual, "2020-06-01"))).IsEquivalentTo(Expected(item => item.Day >= new DateOnly(2020, 6, 1)));
        await Assert.That(await Apply(document, Where(document, "Day", FilterOperator.EqualTo, "2020-01-11"))).IsEquivalentTo([10L]);
        await Assert.That(await Apply(document, Where(document, "When", FilterOperator.GreaterThan, "2024-03-01 12:05:00"))).IsEquivalentTo(Expected(item => item.When > new DateTime(2024, 3, 1, 12, 5, 0, DateTimeKind.Utc)));
        await Assert.That(await Apply(document, Where(document, "When", FilterOperator.LessThan, "2024-03-01T12:00:10Z"))).IsEquivalentTo(Expected(item => item.When < new DateTime(2024, 3, 1, 12, 0, 10, DateTimeKind.Utc)));
        await Assert.That(await Apply(document, Where(document, "Clock", FilterOperator.GreaterThanOrEqual, "01:05:00"))).IsEquivalentTo(Expected(item => item.Clock >= new TimeOnly(1, 5, 0)));
        await Assert.That(await Apply(document, Where(document, "Price", FilterOperator.GreaterThanOrEqual, "100.5"))).IsEquivalentTo(Expected(item => item.Price >= 100.5m));
        await Assert.That(await Apply(document, Where(document, "Price", FilterOperator.EqualTo, "206.25"))).IsEquivalentTo([206L]);
        await Assert.That(await Apply(document, Where(document, "Price", FilterOperator.LessThan, "3.123456"))).IsEquivalentTo([0L, 1L, 2L]);
        await Assert.That(await Apply(document, Where(document, "Unsigned", FilterOperator.GreaterThan, "4294967000"))).IsEquivalentTo(Expected(item => item.Unsigned > 4294967000u));
        await Assert.That(await Apply(document, Where(document, "Key", FilterOperator.EqualTo, TempFolder.Make(5).Key.ToString()))).IsEquivalentTo([5L]);
    }

    [Test]
    public async Task Binary_IsComparedByItsBytes_GivenAsTextOrAsHex()
    {
        using var folder = new TempFolder();
        using var document = ParquetDocument.Open(Sample(folder));

        await Assert.That(await Apply(document, Where(document, "Blob", FilterOperator.EqualTo, "0xDEADBEEF"))).IsEquivalentTo(Expected(item => item.Blob is not null));
        await Assert.That(await Apply(document, Where(document, "Blob", FilterOperator.Contains, "0xADBE"))).IsEquivalentTo(Expected(item => item.Blob is not null));
        await Assert.That(await Apply(document, Where(document, "Blob", FilterOperator.IsNull))).IsEquivalentTo(Expected(item => item.Blob is null));
    }

    [Test]
    public async Task ARowOfAList_HoldsAConditionWhenAnyOfItsValuesDoes()
    {
        using var folder = new TempFolder();
        using var document = ParquetDocument.Open(Sample(folder));

        var has = await Apply(document, Where(document, "Tags[]", FilterOperator.EqualTo, "301"));
        await Assert.That(has).IsEquivalentTo(Expected(item => item.Tags?.Contains(301) == true));
        await Assert.That(has.Length).IsGreaterThan(0);

        var big = await Apply(document, Where(document, "Tags[]", FilterOperator.GreaterThanOrEqual, "4400"));
        await Assert.That(big).IsEquivalentTo(Expected(item => item.Tags?.Any(tag => tag >= 4400) == true));

        var without = await Apply(document, Where(document, "Tags[]", FilterOperator.NotEqualTo, "301"));
        await Assert.That(without).IsEquivalentTo(Expected(item => item.Tags?.Contains(301) != true));

        var nullList = await Apply(document, Where(document, "Tags[]", FilterOperator.IsNull));
        await Assert.That(nullList).IsEquivalentTo(Expected(item => item.Tags is null));

        var anyValue = await Apply(document, Where(document, "Tags[]", FilterOperator.IsNotNull));
        await Assert.That(anyValue).IsEquivalentTo(Expected(item => item.Tags is not null));
    }

    [Test]
    public async Task AFieldOfAnObject_IsFilteredLikeAnyColumn()
    {
        using var folder = new TempFolder();
        using var document = ParquetDocument.Open(Sample(folder));

        var city = await Apply(document, Where(document, "Where.City", FilterOperator.EqualTo, "city-3"));
        await Assert.That(city).IsEquivalentTo(Expected(item => item.Where?.City == "city-3"));

        var noObject = await Apply(document, Where(document, "Where.City", FilterOperator.IsNull));
        await Assert.That(noObject).IsEquivalentTo(Expected(item => item.Where is null));
    }

    [Test]
    public async Task Cells_AreReadFromTheRowsOfTheFilter_AndTheRowOfTheFileIsKnown()
    {
        using var folder = new TempFolder();
        using var document = ParquetDocument.Open(Sample(folder));
        await Apply(document, Where(document, "Id", FilterOperator.GreaterThanOrEqual, "440"));
        int id = document.Columns.First(c => c.Name == "Id").Index;

        await Assert.That(document.RowCount).IsEqualTo(10);
        document.Request(0, 9, id, id);
        Cell cell = default;
        for (int attempt = 0; attempt < 400 && (cell = document.Cell(3, id)).State == CellState.Loading; attempt++)
        {
            await Task.Delay(10);
        }

        await Assert.That(cell.Text).IsEqualTo("443");
        await Assert.That(document.FileRow(3)).IsEqualTo(443);
        await Assert.That(document.FullText(9, id)).IsEqualTo("449");
        await Assert.That(document.Cell(10, id).State).IsEqualTo(CellState.None);
        await Assert.That(document.FileRow(10)).IsEqualTo(-1);
        await Assert.That(document.RowOfFileRow(443)).IsEqualTo(3);
        await Assert.That(document.RowOfFileRow(5)).IsEqualTo(0);
    }

    [Test]
    public async Task WhenAFilterIsRemoved_AllTheRowsAreShownAgain()
    {
        using var folder = new TempFolder();
        using var document = ParquetDocument.Open(Sample(folder));
        await Apply(document, Where(document, "Id", FilterOperator.EqualTo, "7"));
        await Assert.That(document.IsFiltered).IsTrue();

        document.SetFilter(null);

        await Assert.That(document.IsFiltered).IsFalse();
        await Assert.That(document.RowCount).IsEqualTo(Rows);
        await Assert.That(document.FileRow(123)).IsEqualTo(123);
        await Assert.That(document.Progress.Active).IsFalse();
    }

    [Test]
    public async Task ConditionsThatAreNotCompleteOrNotValid_AreLeftOut()
    {
        using var folder = new TempFolder();
        using var document = ParquetDocument.Open(Sample(folder));
        var empty = Where(document, "Id", FilterOperator.EqualTo);
        var wrong = Where(document, "Id", FilterOperator.EqualTo, "twelve");

        await Assert.That(empty.TryCompile(false, out var compiled, out var error)).IsFalse();
        await Assert.That(compiled).IsNull();
        await Assert.That(error).IsNull();
        await Assert.That(wrong.TryCompile(false, out _, out error)).IsFalse();
        await Assert.That(error).IsEqualTo("not a number");
        await Assert.That(Where(document, "Id", FilterOperator.Contains, "1").TryCompile(false, out _, out error)).IsFalse();
        await Assert.That(error).Contains("does not apply");
        await Assert.That(Where(document, "Day", FilterOperator.EqualTo, "tomorrow").TryCompile(false, out _, out error)).IsFalse();
        await Assert.That(error).Contains("date");
        await Assert.That(Where(document, "Key", FilterOperator.EqualTo, "x").TryCompile(false, out _, out error)).IsFalse();
        await Assert.That(Where(document, "Flag", FilterOperator.EqualTo, "maybe").TryCompile(false, out _, out error)).IsFalse();
        await Assert.That(Where(document, "Unsigned", FilterOperator.EqualTo, "-1").TryCompile(false, out _, out error)).IsFalse();
        await Assert.That(Where(document, "Price", FilterOperator.EqualTo, "1.2.3").TryCompile(false, out _, out error)).IsFalse();
        await Assert.That(Where(document, "Clock", FilterOperator.EqualTo, "25:00:00").TryCompile(false, out _, out error)).IsFalse();
        await Assert.That(Where(document, "When", FilterOperator.EqualTo, "never").TryCompile(false, out _, out error)).IsFalse();

        var rows = await Apply(document, new RowFilter([empty, wrong]));
        await Assert.That(document.IsFiltered).IsFalse();
        await Assert.That(rows.Length).IsEqualTo(Rows);
    }

    [Test]
    public async Task NothingHoldingTheFilter_ShowsNoRow_AndTheOperatorsOfEachColumnAreThoseThatApply()
    {
        using var folder = new TempFolder();
        using var document = ParquetDocument.Open(Sample(folder));

        await Assert.That(await Apply(document, Where(document, "Id", FilterOperator.LessThan, "0"))).IsEmpty();
        await Assert.That(document.RowCount).IsEqualTo(0);
        await Assert.That(document.Progress.GroupsSkipped).IsEqualTo(5);

        var text = FilterOperators.For(document.Columns.First(c => c.Name == "Name"));
        await Assert.That(text).Contains(FilterOperator.Contains);
        var number = FilterOperators.For(document.Columns.First(c => c.Name == "Id"));
        await Assert.That(number).DoesNotContain(FilterOperator.Contains);
        await Assert.That(number).Contains(FilterOperator.IsNull);
        var flag = FilterOperators.For(document.Columns.First(c => c.Name == "Flag"));
        await Assert.That(flag).DoesNotContain(FilterOperator.LessThan);
        await Assert.That(FilterOperators.Label(FilterOperator.NotContains)).IsEqualTo("does not contain");
        await Assert.That(FilterOperators.IsNullTest(FilterOperator.IsNull)).IsTrue();
    }

    [Test]
    public async Task ARequiredColumn_HasNoNulls_AndItsRowGroupsAreNotRead()
    {
        using var folder = new TempFolder();
        using var document = ParquetDocument.Open(Sample(folder));

        var rows = await Apply(document, Where(document, "Id", FilterOperator.IsNull));

        await Assert.That(rows).IsEmpty();
        await Assert.That(document.Progress.GroupsSkipped).IsEqualTo(5);
    }

    [Test]
    public async Task LongText_IsComparedWhateverTheCase_AndTheCaseOfLettersCanCount()
    {
        using var folder = new TempFolder();
        string path = folder.Write("long.parquet", Enumerable.Range(0, 300).Select(i => new Item { Id = i, Name = new string('x', 700) + (i % 3 == 0 ? "NEEDLE" : "needle") + i }), 100);
        using var document = ParquetDocument.Open(path);

        var any = await Apply(document, Where(document, "Name", FilterOperator.Contains, "Needle"));
        var exact = await Apply(document, Where(document, "Name", FilterOperator.Contains, "NEEDLE"), matchCase: true);
        var after = await Apply(document, Where(document, "Name", FilterOperator.GreaterThan, new string('X', 700) + "NEEDLE5"));

        await Assert.That(any.Length).IsEqualTo(300);
        await Assert.That(exact.Length).IsEqualTo(100);
        await Assert.That(after.Length).IsGreaterThan(0);
    }

    [Test]
    public async Task AFilter_OfAColumnWithAnInt96Timestamp_ComparesItsMoments()
    {
        using var folder = new TempFolder();
        using var document = ParquetDocument.Open(folder.WriteInt96("legacy.parquet"));

        var all = await Apply(document, Where(document, "legacy", FilterOperator.GreaterThan, "1900-01-01"));
        var none = await Apply(document, Where(document, "legacy", FilterOperator.LessThan, "1900-01-01"));

        var later = await Apply(document, Where(document, "legacy", FilterOperator.GreaterThanOrEqual, "2020-01-01 00:00:00.5"));

        // Of the four rows, one is null.
        await Assert.That(all).IsEquivalentTo([0L, 2L, 3L]);
        await Assert.That(none).IsEmpty();
        await Assert.That(later).IsEquivalentTo([3L]);
    }

    [Test]
    public async Task WhenOneConditionDecidesAll_TheOthersAreNotAsked()
    {
        using var folder = new TempFolder();
        using var document = ParquetDocument.Open(Sample(folder));

        var everything = await Apply(document, new RowFilter([Where(document, "Id", FilterOperator.GreaterThanOrEqual, "0"), Where(document, "Name", FilterOperator.EqualTo, "name-8")], MatchAll: false));
        var nothing = await Apply(document, new RowFilter([Where(document, "Id", FilterOperator.LessThan, "0"), Where(document, "Name", FilterOperator.EqualTo, "name-8")], MatchAll: true));

        await Assert.That(everything.Length).IsEqualTo(Rows);
        await Assert.That(nothing).IsEmpty();
        await Assert.That(Where(document, "Clock", FilterOperator.GreaterThanOrEqual, "01:05:00Z").TryCompile(false, out var compiled, out _)).IsTrue();
        await Assert.That(compiled).IsNotNull();
    }

    [Test]
    public async Task AFileWithNoRows_HasNothingToScan()
    {
        using var folder = new TempFolder();
        using var document = ParquetDocument.Open(folder.Write("empty.parquet", Array.Empty<Item>()));

        document.SetFilter(new RowFilter([Where(document, "Id", FilterOperator.EqualTo, "1")]));

        await Assert.That(document.RowCount).IsEqualTo(0);
        await Assert.That(document.Progress.Active).IsFalse();
        await Assert.That(document.FileRow(0)).IsEqualTo(-1);
        await Assert.That(document.RowOfFileRow(5)).IsEqualTo(0);
    }

    [Test]
    public async Task APageThatIsDamaged_StopsTheScan_WhichSaysWhy()
    {
        using var folder = new TempFolder();
        string path = folder.Write("damaged.parquet", Enumerable.Range(0, 200).Select(TempFolder.Make), 100);
        var bytes = File.ReadAllBytes(path);
        Array.Fill(bytes, (byte)0xFF, 4, 48);
        File.WriteAllBytes(path, bytes);
        using var document = ParquetDocument.Open(path);

        document.SetFilter(new RowFilter([Where(document, "Id", FilterOperator.GreaterThan, "-5")]));
        for (int attempt = 0; attempt < 1000 && document.Progress.Error is null; attempt++)
        {
            await Task.Delay(10);
        }

        await Assert.That(document.Progress.Error).IsNotNull();
        await Assert.That(document.Progress.Active).IsFalse();
    }

    [Test]
    public async Task AFilterThatIsReplacedWhileItScans_LeavesTheRowsOfTheOneThatIsSet()
    {
        using var folder = new TempFolder();
        using var document = ParquetDocument.Open(Sample(folder));

        document.SetFilter(new RowFilter([Where(document, "Name", FilterOperator.Contains, "9")]));
        var rows = await Apply(document, Where(document, "Id", FilterOperator.EqualTo, "12"));

        await Assert.That(rows).IsEquivalentTo([12L]);
    }

    [Test]
    public async Task BytesAreComparedAtTheirStartAndTheirEnd_AndABooleanCanBeSaidAsNo()
    {
        using var folder = new TempFolder();
        using var document = ParquetDocument.Open(Sample(folder));

        await Assert.That(await Apply(document, Where(document, "Blob", FilterOperator.StartsWith, "0xDEAD"))).IsEquivalentTo(Expected(item => item.Blob is not null));
        await Assert.That(await Apply(document, Where(document, "Blob", FilterOperator.EndsWith, "0xBEEF"))).IsEquivalentTo(Expected(item => item.Blob is not null));
        await Assert.That(await Apply(document, Where(document, "Blob", FilterOperator.EndsWith, "0xDEAD"))).IsEmpty();
        await Assert.That(await Apply(document, Where(document, "Flag", FilterOperator.EqualTo, "no"))).IsEquivalentTo(Expected(item => !item.Flag));
        await Assert.That(Where(document, "Flag", FilterOperator.EqualTo, "0").TryCompile(false, out var compiled, out _)).IsTrue();
        await Assert.That(compiled).IsNotNull();
    }

    [Test]
    public async Task AnInt96ColumnNeedsADateAndTime()
    {
        using var folder = new TempFolder();
        using var document = ParquetDocument.Open(folder.WriteInt96("legacy.parquet"));

        var condition = Where(document, "legacy", FilterOperator.EqualTo, "never");

        await Assert.That(condition.TryCompile(false, out _, out var error)).IsFalse();
        await Assert.That(error).Contains("date");
    }
}
