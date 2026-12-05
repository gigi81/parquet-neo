namespace ParquetNeo.Gui.Data;

/// <summary>The rows of a row group that a filter lets through, as their positions in it.</summary>
internal sealed class GroupHits
{
    private readonly int[]? _rows;

    private GroupHits(int count, int[]? rows)
    {
        Count = count;
        _rows = rows;
    }

    /// <summary>How many rows.</summary>
    public int Count { get; }

    /// <summary>No row.</summary>
    public static GroupHits None { get; } = new(0, []);

    /// <summary>Every row of a row group: nothing is kept for them.</summary>
    public static GroupHits All(int rows) => new(rows, null);

    /// <summary>The rows that are <c>true</c>.</summary>
    public static GroupHits Of(bool[] matches)
    {
        int count = matches.AsSpan().Count(true);

        if (count == matches.Length)
        {
            return All(count);
        }

        if (count == 0)
        {
            return None;
        }

        var rows = new int[count];
        int next = 0;
        for (int row = 0; row < matches.Length; row++)
        {
            if (matches[row])
            {
                rows[next++] = row;
            }
        }

        return new GroupHits(count, rows);
    }

    /// <summary>The position in the row group of the row at a position among the hits.</summary>
    public int At(int index) => _rows is null ? index : _rows[index];

    /// <summary>The position among the hits of the first one at or after a row of the row group; <see cref="Count"/> when there is none.</summary>
    public int IndexAtOrAfter(int row)
    {
        if (_rows is null)
        {
            return Math.Min(row, Count);
        }

        int index = Array.BinarySearch(_rows, row);
        return index >= 0 ? index : ~index;
    }
}

/// <summary>
/// The rows a filter lets through, in the order of the file: for each row group that has been scanned, which of its rows. The rows of the
/// grid are the positions among them. A selection is never changed: a scan that goes on makes a longer one.
/// </summary>
internal sealed class RowSelection
{
    private readonly long[] _starts;
    private readonly GroupHits[] _hits;

    /// <param name="starts">Where the hits of each row group start among all of them, and their number at the end.</param>
    /// <param name="hits">The hits of the first row groups: the ones that have been scanned.</param>
    public RowSelection(long[] starts, GroupHits[] hits)
    {
        _starts = starts;
        _hits = hits;
    }

    /// <summary>How many rows the filter lets through (so far, when the scan is not over).</summary>
    public long Count => _starts[^1];

    /// <summary>How many row groups are in it.</summary>
    public int Groups => _hits.Length;

    /// <summary>Where the rows of a row group start among the rows of the selection.</summary>
    public long StartOf(int group) => _starts[group];

    /// <summary>The rows of a row group that are in the selection.</summary>
    public GroupHits HitsOf(int group) => _hits[group];

    /// <summary>How many rows of a row group are in the selection.</summary>
    public int HitsIn(int group) => _hits[group].Count;

    /// <summary>The row group of a row of the selection, and the position in it of the row, as it is in the file.</summary>
    public (int Group, int Row) Locate(long row)
    {
        int group = ParquetDocument.GroupOf(_starts, row);
        return (group, _hits[group].At((int)(row - _starts[group])));
    }

    /// <summary>The first row of the selection that is in a row group, or that is after it when there is none: <see cref="Count"/> at the most.</summary>
    public long FirstRowAtOrAfter(int group, int row)
    {
        if (group >= _hits.Length)
        {
            return Count;
        }

        return _starts[group] + _hits[group].IndexAtOrAfter(row);
    }

    /// <summary>The first row group after another (or before it) that has rows in the selection, or -1.</summary>
    public int NextGroupWithRows(int group, int direction)
    {
        for (int next = group + direction; next >= 0 && next < _hits.Length; next += direction)
        {
            if (_hits[next].Count > 0)
            {
                return next;
            }
        }

        return -1;
    }
}
