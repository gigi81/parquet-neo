using System.Text;

namespace ParquetNeo.Gui.Data;

/// <summary>The values of the entries of a column chunk, as they are stored, in an array of their own type so that they take little memory.</summary>
internal interface IValueStore
{
    /// <summary>The bytes the values take.</summary>
    long SizeBytes { get; }

    /// <summary>The value of an entry as text, of at most <paramref name="maxChars"/> characters when it is long text.</summary>
    string Format(int entry, int maxChars);
}

internal sealed class Int32Values(int[] values, ValueFormat format) : IValueStore
{
    public int[] Values => values;

    public long SizeBytes => values.Length * (long)sizeof(int);

    public string Format(int entry, int maxChars) => format.Format(values[entry]);
}

internal sealed class Int64Values(long[] values, ValueFormat format) : IValueStore
{
    public long[] Values => values;

    public long SizeBytes => values.Length * (long)sizeof(long);

    public string Format(int entry, int maxChars) => format.Format(values[entry]);
}

internal sealed class SingleValues(float[] values) : IValueStore
{
    public float[] Values => values;

    public long SizeBytes => values.Length * (long)sizeof(float);

    public string Format(int entry, int maxChars) => ValueFormat.Format(values[entry]);
}

internal sealed class DoubleValues(double[] values) : IValueStore
{
    public double[] Values => values;

    public long SizeBytes => values.Length * (long)sizeof(double);

    public string Format(int entry, int maxChars) => ValueFormat.Format(values[entry]);
}

internal sealed class BooleanValues(bool[] values) : IValueStore
{
    public bool[] Values => values;

    public long SizeBytes => values.Length;

    public string Format(int entry, int maxChars) => ValueFormat.Format(values[entry]);
}

/// <summary>Values that are sequences of bytes.</summary>
internal interface IByteValues : IValueStore
{
    /// <summary>The bytes of an entry.</summary>
    ReadOnlySpan<byte> At(int entry);
}

/// <summary>Values of any length, one after the other in one array, with where each starts: a million strings are two arrays, not a million objects.</summary>
internal sealed class ByteArrayValues(byte[] data, int[] offsets, ValueFormat format) : IByteValues
{
    public ReadOnlySpan<byte> At(int entry) => data.AsSpan(offsets[entry], offsets[entry + 1] - offsets[entry]);

    public long SizeBytes => data.Length + (offsets.Length * (long)sizeof(int));

    /// <summary>The offsets have one more entry than there are values: where the one after the last would start.</summary>
    public string Format(int entry, int maxChars) => format.Format(data.AsSpan(offsets[entry], offsets[entry + 1] - offsets[entry]), maxChars);
}

/// <summary>Values that are all the same number of bytes (a UUID, a decimal, a half precision number).</summary>
internal sealed class FixedBytesValues(byte[] data, int width, ValueFormat format) : IByteValues
{
    public ReadOnlySpan<byte> At(int entry) => data.AsSpan(entry * width, width);

    public long SizeBytes => data.Length;

    public string Format(int entry, int maxChars) => format.Format(data.AsSpan(entry * width, width), maxChars);
}

/// <summary>
/// The values of one column of one row group, kept in memory to show its cells. A cell that is null is <c>null</c>; a column that is
/// repeated (a list) is shown as the values of the row between brackets.
/// </summary>
internal sealed class ColumnChunk
{
    private readonly IValueStore? _store;
    private readonly byte[]? _definition;
    private readonly int[]? _rowStarts;
    private readonly int _maxDefinition;
    private readonly int _definitionBeforeRepeated;
    private readonly string? _error;

    /// <param name="store">The values of the entries.</param>
    /// <param name="definition">The definition level of each entry; <c>null</c> when every entry has a value.</param>
    /// <param name="rowStarts">For a repeated column, where the entries of each row start, and the number of entries at the end; <c>null</c> when a row is an entry.</param>
    /// <param name="rows">The number of rows.</param>
    /// <param name="maxDefinition">The definition level of an entry that has a value.</param>
    /// <param name="definitionBeforeRepeated">The definition level of a row that has no entries because its list is empty; below it, the list is null.</param>
    public ColumnChunk(IValueStore store, byte[]? definition, int[]? rowStarts, int rows, int maxDefinition, int definitionBeforeRepeated)
    {
        _store = store;
        _definition = definition;
        _rowStarts = rowStarts;
        Rows = rows;
        _maxDefinition = maxDefinition;
        _definitionBeforeRepeated = definitionBeforeRepeated;
        SizeBytes = store.SizeBytes + (definition?.Length ?? 0) + ((rowStarts?.Length ?? 0) * (long)sizeof(int));
    }

    private ColumnChunk(string error)
    {
        _error = error;
        SizeBytes = error.Length * 2L;
    }

    /// <summary>The number of rows.</summary>
    public int Rows { get; }

    /// <summary>The values of the entries, or <c>null</c> for a chunk that could not be read.</summary>
    public IValueStore? Store => _store;

    /// <summary>The bytes the chunk takes in memory.</summary>
    public long SizeBytes { get; }

    /// <summary>Whether reading the column failed; the chunk then holds why.</summary>
    public bool IsError => _error is not null;

    public string? Error => _error;

    /// <summary>What is kept instead of a chunk that could not be read, so that it is not read again at every frame.</summary>
    public static ColumnChunk Failed(string error) => new(error);

    /// <summary>The cell of a row as text, or <c>null</c> when it is null.</summary>
    public string? Cell(int row, int maxChars = ValueFormat.CellChars)
    {
        if (_store is null)
        {
            return "⚠ " + _error;
        }

        if ((uint)row >= (uint)Rows)
        {
            return string.Empty;
        }

        if (_rowStarts is null)
        {
            return _definition is not null && _definition[row] < _maxDefinition ? null : _store.Format(row, maxChars);
        }

        return List(row, maxChars);
    }

    /// <summary>Whether the cell of a row is null (a list that is null, not one that is empty).</summary>
    public bool IsNullRow(int row)
    {
        if (_rowStarts is null)
        {
            return _definition is not null && _definition[row] < _maxDefinition;
        }

        int start = _rowStarts[row];
        return _rowStarts[row + 1] - start == 1 && _definition![start] < _definitionBeforeRepeated;
    }

    /// <summary>
    /// Which rows a condition holds for. A row of a list holds it when any of its values does. A value that is null holds no condition; the
    /// conditions that say <i>not</i> (not equal, does not contain) are the opposite of the ones that do, so they hold for it.
    /// </summary>
    /// <exception cref="InvalidDataException">The chunk could not be read.</exception>
    public bool[] Match(CompiledCondition condition)
    {
        if (_store is null)
        {
            throw new InvalidDataException(_error);
        }

        var result = new bool[Rows];
        if (condition.Operator is FilterOperator.IsNull or FilterOperator.IsNotNull)
        {
            bool wantNull = condition.Operator == FilterOperator.IsNull;
            for (int row = 0; row < result.Length; row++)
            {
                result[row] = IsNullRow(row) == wantNull;
            }

            return result;
        }

        var test = condition.Bind(_store);
        bool negated = condition.Negated;
        for (int row = 0; row < result.Length; row++)
        {
            bool any = false;
            if (_rowStarts is null)
            {
                any = (_definition is null || _definition[row] >= _maxDefinition) && test(row);
            }
            else
            {
                for (int entry = _rowStarts[row]; entry < _rowStarts[row + 1] && !any; entry++)
                {
                    any = _definition![entry] >= _maxDefinition && test(entry);
                }
            }

            result[row] = any != negated;
        }

        return result;
    }

    private string? List(int row, int maxChars)
    {
        int start = _rowStarts![row];
        int end = _rowStarts[row + 1];
        if (end - start == 1 && _definition![start] <= _definitionBeforeRepeated)
        {
            return _definition[start] < _definitionBeforeRepeated ? null : "[]";
        }

        var text = new StringBuilder("[");
        for (int entry = start; entry < end; entry++)
        {
            if (entry > start)
            {
                text.Append(", ");
            }

            text.Append(_definition![entry] < _maxDefinition ? "null" : _store!.Format(entry, maxChars));
            if (text.Length > maxChars)
            {
                text.Length = maxChars;
                return text.Append('…').ToString();
            }
        }

        return text.Append(']').ToString();
    }
}
