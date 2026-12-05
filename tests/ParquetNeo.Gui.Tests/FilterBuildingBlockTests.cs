using Avalonia.Controls;
using Avalonia.Interactivity;
using ParquetNeo.Gui.Controls;
using ParquetNeo.Gui.Data;
using ParquetNeo.Statistics;

namespace ParquetNeo.Gui.Tests;

/// <summary>The parts of filtering one at a time: what statistics rule out, the stores a condition is asked of, and the hits of a row group.</summary>
public class FilterBuildingBlockTests
{
    private static ParquetDocument Open(TempFolder folder) => ParquetDocument.Open(folder.Write("sample.parquet", Enumerable.Range(0, 450).Select(TempFolder.Make), 100));

    private static CompiledCondition Compile(ParquetDocument document, string column, FilterOperator filterOperator, string value = "", bool matchCase = false)
    {
        var condition = new FilterCondition(document.Columns.First(c => c.Name == column), filterOperator, value);
        condition.TryCompile(matchCase, out var compiled, out _);
        return compiled!;
    }

    private static ColumnStatistics Bounds(object? min, object? max, long? nulls = 0) => new(min, max, nulls, null, true, true);

    [Test]
    public async Task TheBoundsOfAColumn_RuleOutRowGroups_WhateverTheirType()
    {
        using var folder = new TempFolder();
        using var document = Open(folder);

        var id = Compile(document, "Id", FilterOperator.EqualTo, "50");
        await Assert.That(id.MayMatch(Bounds(0L, 99L))).IsTrue();
        await Assert.That(id.MayMatch(Bounds(100L, 199L))).IsFalse();
        await Assert.That(id.MayMatch(Bounds(0L, 40L))).IsFalse();
        await Assert.That(Compile(document, "Id", FilterOperator.LessThan, "50").MayMatch(Bounds(50L, 90L))).IsFalse();
        await Assert.That(Compile(document, "Id", FilterOperator.LessThanOrEqual, "50").MayMatch(Bounds(50L, 90L))).IsTrue();
        await Assert.That(Compile(document, "Id", FilterOperator.GreaterThan, "50").MayMatch(Bounds(0L, 50L))).IsFalse();
        await Assert.That(Compile(document, "Id", FilterOperator.GreaterThanOrEqual, "50").MayMatch(Bounds(0L, 50L))).IsTrue();

        await Assert.That(Compile(document, "Maybe", FilterOperator.EqualTo, "5").MayMatch(Bounds(0, 10))).IsTrue();
        await Assert.That(Compile(document, "Maybe", FilterOperator.EqualTo, "5").MayMatch(Bounds(6, 10))).IsFalse();
        await Assert.That(Compile(document, "Score", FilterOperator.GreaterThan, "10").MayMatch(Bounds(0.0, 5.0))).IsFalse();
        await Assert.That(Compile(document, "Score", FilterOperator.GreaterThan, "10").MayMatch(Bounds(0.0, double.NaN))).IsTrue();
        await Assert.That(Compile(document, "Ratio", FilterOperator.LessThan, "1").MayMatch(Bounds(2f, 3f))).IsFalse();
        await Assert.That(Compile(document, "Flag", FilterOperator.EqualTo, "true").MayMatch(Bounds(false, false))).IsFalse();
        await Assert.That(Compile(document, "Flag", FilterOperator.EqualTo, "true").MayMatch(Bounds(false, true))).IsTrue();

        var text = Compile(document, "Name", FilterOperator.EqualTo, "m", matchCase: true);
        await Assert.That(text.MayMatch(Bounds("a"u8.ToArray(), "k"u8.ToArray()))).IsFalse();
        await Assert.That(text.MayMatch(Bounds("a"u8.ToArray(), "z"u8.ToArray()))).IsTrue();

        // The case of letters does not order the bytes of text, so nothing is ruled out; nor by what has no bounds.
        await Assert.That(Compile(document, "Name", FilterOperator.EqualTo, "m").MayMatch(Bounds("a"u8.ToArray(), "k"u8.ToArray()))).IsTrue();
        await Assert.That(id.MayMatch(null)).IsTrue();
        await Assert.That(id.MayMatch(Bounds(null, null))).IsTrue();
        await Assert.That(id.MayMatch(Bounds("a", "b"))).IsTrue();
        await Assert.That(Compile(document, "Id", FilterOperator.NotEqualTo, "50").MayMatch(Bounds(100L, 199L))).IsTrue();
        await Assert.That(Compile(document, "Name", FilterOperator.Contains, "zzz").MayMatch(Bounds("a"u8.ToArray(), "b"u8.ToArray()))).IsTrue();
    }

    [Test]
    public async Task ARowGroupWithNoNulls_CannotHoldIsNull_ButAListMayHaveNullsTheStatisticsDoNotCount()
    {
        using var folder = new TempFolder();
        using var document = Open(folder);

        var name = Compile(document, "Name", FilterOperator.IsNull);
        await Assert.That(name.MayMatch(Bounds(null, null, nulls: 0))).IsFalse();
        await Assert.That(name.MayMatch(Bounds(null, null, nulls: 3))).IsTrue();
        await Assert.That(name.MayMatch(Bounds(null, null, nulls: null))).IsTrue();
        await Assert.That(name.MayMatch(null)).IsTrue();

        await Assert.That(Compile(document, "Id", FilterOperator.IsNull).MayMatch(null)).IsFalse();
        await Assert.That(Compile(document, "Tags[]", FilterOperator.IsNull).MayMatch(Bounds(null, null, nulls: 0))).IsTrue();
        await Assert.That(Compile(document, "Name", FilterOperator.IsNotNull).MayMatch(Bounds(null, null, nulls: 0))).IsTrue();
    }

    [Test]
    public async Task AConditionAskedOfValuesOfAnotherTypeHoldsForNone()
    {
        using var folder = new TempFolder();
        using var document = Open(folder);
        var id = Compile(document, "Id", FilterOperator.EqualTo, "1");

        var test = id.Bind(new BooleanValues([true, false]));

        await Assert.That(test(0)).IsFalse();
        await Assert.That(test(1)).IsFalse();
    }

    [Test]
    public async Task ValuesThatAreNotValidForTheirColumn_AreSaidSo()
    {
        using var folder = new TempFolder();
        using var document = Open(folder);
        string? Why(string column, string value, FilterOperator filterOperator = FilterOperator.EqualTo)
        {
            new FilterCondition(document.Columns.First(c => c.Name == column), filterOperator, value).TryCompile(false, out _, out var error);
            return error;
        }

        await Assert.That(Why("Score", "abc")).IsEqualTo("not a number");
        await Assert.That(Why("Ratio", "NaN")).IsEqualTo("not a number");
        await Assert.That(Why("Maybe", "1e")).IsEqualTo("not a number");
        await Assert.That(Why("Price", "")).IsNull();
        await Assert.That(Why("Blob", "0xZZ")).IsNull();
        await Assert.That(Why("Key", "1", FilterOperator.Contains)).Contains("does not apply");
    }

    [Test]
    public async Task TheHitsOfARowGroup_AreItsRowsThatAreTrue_AndAllOfThemCostNothing()
    {
        var some = GroupHits.Of([false, true, false, true, true]);
        var all = GroupHits.Of([true, true, true]);
        var none = GroupHits.Of([false, false]);

        await Assert.That(some.Count).IsEqualTo(3);
        await Assert.That(some.At(1)).IsEqualTo(3);
        await Assert.That(some.IndexAtOrAfter(2)).IsEqualTo(1);
        await Assert.That(some.IndexAtOrAfter(3)).IsEqualTo(1);
        await Assert.That(some.IndexAtOrAfter(9)).IsEqualTo(3);
        await Assert.That(all.Count).IsEqualTo(3);
        await Assert.That(all.At(2)).IsEqualTo(2);
        await Assert.That(all.IndexAtOrAfter(7)).IsEqualTo(3);
        await Assert.That(none).IsEqualTo(GroupHits.None);
    }

    [Test]
    public async Task ASelection_FindsTheRowGroupAndTheRowOfEachOfItsRows_AndTheNextRowGroupWithRows()
    {
        var selection = new Gui.Data.RowSelection([0, 2, 2, 5], [GroupHits.Of([true, false, true]), GroupHits.None, GroupHits.All(3)]);

        await Assert.That(selection.Count).IsEqualTo(5);
        await Assert.That(selection.Groups).IsEqualTo(3);
        await Assert.That(selection.Locate(1)).IsEqualTo((0, 2));
        await Assert.That(selection.Locate(2)).IsEqualTo((2, 0));
        await Assert.That(selection.Locate(4)).IsEqualTo((2, 2));
        await Assert.That(selection.HitsIn(1)).IsEqualTo(0);
        await Assert.That(selection.NextGroupWithRows(0, 1)).IsEqualTo(2);
        await Assert.That(selection.NextGroupWithRows(2, -1)).IsEqualTo(0);
        await Assert.That(selection.NextGroupWithRows(2, 1)).IsEqualTo(-1);
        await Assert.That(selection.FirstRowAtOrAfter(0, 1)).IsEqualTo(1);
        await Assert.That(selection.FirstRowAtOrAfter(1, 0)).IsEqualTo(2);
        await Assert.That(selection.FirstRowAtOrAfter(7, 0)).IsEqualTo(5);
    }

    [Test]
    public async Task ThePanel_RemovesAConditionWithItsButton_AndNeedsAFileToAddOne()
    {
        using var folder = new TempFolder();
        using var document = Open(folder);

        // Controls belong to the thread of the application.
        var (rowsWithoutFile, rowsLeft, changes, active, signature, status, rowsAfterClear) = await HeadlessApp.Session.Dispatch(
            () =>
            {
                var panel = new FilterPanel();
                panel.AddFor(null);
                int withoutFile = panel.Rows.Count;

                panel.SetDocument(document);
                panel.AddFor(document.Columns[0]);
                panel.Add(new FilterCondition(document.Columns[0], FilterOperator.EqualTo, "1"));
                int edits = 0;
                panel.Changed += () => edits++;
                var remove = ((Grid)panel.Rows[0].Root.Child!).Children.OfType<Button>().First();
                remove.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                var result = (withoutFile, panel.Rows.Count, edits, panel.ActiveCount, panel.Signature, string.Empty, 0);
                panel.ShowProgress(null);
                result.Item6 = panel.StatusText!;
                panel.Clear();
                panel.Clear();
                result.Item7 = panel.Rows.Count;
                return result;
            },
            CancellationToken.None);

        await Assert.That(rowsWithoutFile).IsEqualTo(0);
        await Assert.That(rowsLeft).IsEqualTo(1);
        await Assert.That(changes).IsEqualTo(1);
        await Assert.That(active).IsEqualTo(1);
        await Assert.That(signature).Contains("0:0:1");
        await Assert.That(status).IsEqualTo(string.Empty);
        await Assert.That(rowsAfterClear).IsEqualTo(0);
    }
}
