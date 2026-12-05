namespace ParquetNeo.Gui.Data;

/// <summary>
/// Puts rows in order by a key each of them has, with the rows that have none (null) after the others, whichever way the order goes. The
/// rows that have the same key stay in the order they were in, so that the order is the same every time. The rows are positions (0, 1, 2...)
/// and the result is those positions, in order.
/// </summary>
internal static class RowSorter
{
    /// <summary>Orders by whole numbers.</summary>
    public static int[] ByLong(long[] keys, bool[] isNull, bool descending) => ByNumber(keys, isNull, descending);

    /// <summary>Orders by numbers with a fraction; a value that is not a number (NaN) is put after the others, like a null.</summary>
    public static int[] ByDouble(double[] keys, bool[] isNull, bool descending)
    {
        for (int i = 0; i < keys.Length; i++)
        {
            if (double.IsNaN(keys[i]))
            {
                isNull[i] = true;
            }
        }

        return ByNumber(keys, isNull, descending);
    }

    /// <summary>
    /// Orders by values of any length (text, bytes): by the first 8 bytes of each as a number, which puts nearly all of them in order at once,
    /// and then the rows that have the same 8 bytes by their whole value.
    /// </summary>
    /// <param name="prefixes">The first 8 bytes of each value, as a number, so that a number says the order of bytes.</param>
    /// <param name="isNull">Which rows have no value.</param>
    /// <param name="descending">Whether the order goes from the largest.</param>
    /// <param name="compare">Compares the values of two rows, given by their positions: below zero, zero, or above zero.</param>
    public static int[] ByBytes(ulong[] prefixes, bool[] isNull, bool descending, Func<int, int, int> compare)
    {
        var (keys, positions, nulls) = Split(prefixes, isNull);
        Array.Sort(keys, positions);
        if (descending)
        {
            Array.Reverse(keys);
            Array.Reverse(positions);
        }

        var order = Comparer<int>.Create((a, b) =>
        {
            int result = compare(a, b);
            if (result == 0)
            {
                return a.CompareTo(b);
            }

            return descending ? -result : result;
        });
        ForEachRun(keys, (start, length) => Array.Sort(positions, start, length, order));
        return [.. positions, .. nulls];
    }

    private static int[] ByNumber<T>(T[] keys, bool[] isNull, bool descending)
        where T : IComparable<T>
    {
        var (values, positions, nulls) = Split(keys, isNull);
        Array.Sort(values, positions);
        if (descending)
        {
            Array.Reverse(values);
            Array.Reverse(positions);
        }

        // Sorting is not stable: the rows with the same key are put back in the order of the file.
        ForEachRun(values, (start, length) => Array.Sort(positions, start, length));
        return [.. positions, .. nulls];
    }

    /// <summary>Takes the rows that have a key apart from those that have none.</summary>
    private static (T[] Keys, int[] Positions, int[] Nulls) Split<T>(T[] keys, bool[] isNull)
    {
        int nullCount = isNull.AsSpan().Count(true);
        var values = new T[keys.Length - nullCount];
        var positions = new int[values.Length];
        var nulls = new int[nullCount];
        int next = 0;
        int nextNull = 0;
        for (int i = 0; i < keys.Length; i++)
        {
            if (isNull[i])
            {
                nulls[nextNull++] = i;
            }
            else
            {
                values[next] = keys[i];
                positions[next++] = i;
            }
        }

        return (values, positions, nulls);
    }

    /// <summary>Calls <paramref name="action"/> with where each run of two or more equal keys starts, and how long it is.</summary>
    private static void ForEachRun<T>(T[] keys, Action<int, int> action)
        where T : IComparable<T>
    {
        for (int start = 0; start < keys.Length;)
        {
            int end = start + 1;
            while (end < keys.Length && keys[end].CompareTo(keys[start]) == 0)
            {
                end++;
            }

            if (end - start > 1)
            {
                action(start, end - start);
            }

            start = end;
        }
    }
}
