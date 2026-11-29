using System.Numerics;
using System.Text;
using ParquetNeo.Metadata;
using ParquetNeo.Schema;
using ParquetNeo.Statistics;

namespace ParquetNeo.Gui.Data;

/// <summary>A column of the file (a leaf of its schema) as the grid shows it.</summary>
internal sealed class ColumnDescription
{
    public ColumnDescription(PrimitiveNode node)
    {
        Node = node;
        Index = node.ColumnIndex;
        Name = DisplayName(node);
        Format = ValueFormat.For(node);
        TypeText = Format.Describe();
        IsRepeated = node.MaxRepetitionLevel > 0;
        IsOptional = node.MaxDefinitionLevel > 0;
        DefinitionBeforeRepeated = OptionalAncestorsAboveFirstRepeated(node);
        DefaultWidth = DefaultWidthOf(Format, node);
    }

    public PrimitiveNode Node { get; }

    /// <summary>The position of the column among the columns of the file.</summary>
    public int Index { get; }

    /// <summary>The names from the top of the schema down to the column, with dots.</summary>
    public string Name { get; }

    public ValueFormat Format { get; }

    /// <summary>The stored type, and what it stands for.</summary>
    public string TypeText { get; }

    /// <summary>Whether the values are numbers, which are shown at the right of their cell.</summary>
    public bool IsNumeric => Node.Type is PhysicalType.Int32 or PhysicalType.Int64 or PhysicalType.Float or PhysicalType.Double
                             && Format.Kind is ValueKind.Plain or ValueKind.Unsigned or ValueKind.Decimal;

    /// <summary>Whether the column is in a list: a row has any number of values.</summary>
    public bool IsRepeated { get; }

    /// <summary>Whether a row can have no value.</summary>
    public bool IsOptional { get; }

    /// <summary>The definition level of a row of a list that has no entries because its list is empty; below it the list is null.</summary>
    public int DefinitionBeforeRepeated { get; }

    /// <summary>How wide the column is at first, in pixels, from what it holds.</summary>
    public double DefaultWidth { get; }

    /// <summary>
    /// The path of a column to the top of the schema, with the groups that only make a list or a map in Parquet left out: <c>Tags[]</c> for the
    /// elements of a list (and <c>Tags[].Name</c> for a field of them) and <c>Prices{}.key</c> and <c>Prices{}.value</c> for those of a map.
    /// </summary>
    internal static string DisplayName(PrimitiveNode node)
    {
        var chain = new List<SchemaNode>();
        for (SchemaNode? current = node; current is { Parent: not null }; current = current.Parent)
        {
            chain.Add(current);
        }

        chain.Reverse();
        var name = new StringBuilder();
        foreach (var step in chain)
        {
            var parent = step.Parent!;
            bool inList = parent.LogicalType?.Kind == LogicalTypeKind.List || parent.ConvertedType == ConvertedType.List;
            bool inMap = parent.LogicalType?.Kind == LogicalTypeKind.Map || parent.ConvertedType is ConvertedType.Map or ConvertedType.MapKeyValue;
            if ((inList || inMap) && step.Repetition == FieldRepetitionType.Repeated)
            {
                name.Append(inList ? "[]" : "{}");
                continue;
            }

            // The element of a list is what the brackets already say.
            var repeated = parent.Parent is { } grand && parent.Repetition == FieldRepetitionType.Repeated
                           && (grand.LogicalType?.Kind == LogicalTypeKind.List || grand.ConvertedType == ConvertedType.List);
            if (repeated)
            {
                continue;
            }

            if (name.Length > 0)
            {
                name.Append('.');
            }

            name.Append(step.Name);
        }

        return name.ToString();
    }

    private static int OptionalAncestorsAboveFirstRepeated(PrimitiveNode node)
    {
        var chain = new List<SchemaNode>();
        for (SchemaNode? current = node; current is { Parent: not null }; current = current.Parent)
        {
            chain.Add(current);
        }

        chain.Reverse();
        return chain.TakeWhile(step => step.Repetition != FieldRepetitionType.Repeated).Count(step => step.Repetition == FieldRepetitionType.Optional);
    }

    private static double DefaultWidthOf(ValueFormat format, PrimitiveNode node) => format.Kind switch
    {
        ValueKind.Timestamp or ValueKind.Int96 => 210,
        ValueKind.Uuid => 290,
        ValueKind.Text or ValueKind.Binary => 220,
        ValueKind.Date or ValueKind.Time => 130,
        ValueKind.Decimal => 140,
        _ => node.Type is PhysicalType.Boolean ? 90 : 120,
    };
}

/// <summary>What the footer of the file says about a column, over all its row groups: nothing of it is read from the data.</summary>
/// <param name="Entries">The values, nulls included: more than the rows for a list.</param>
/// <param name="NullCount">How many are null; <c>null</c> when a row group does not say.</param>
/// <param name="Min">The smallest value, as text; <c>null</c> when a row group has none (or has no statistics).</param>
/// <param name="Max">The largest value, as text.</param>
/// <param name="Distinct">How many different values, when the file has one row group that says.</param>
/// <param name="CompressedBytes">What the column takes in the file.</param>
/// <param name="UncompressedBytes">What it takes once the pages are decompressed.</param>
/// <param name="Codecs">The compression of the pages, as text.</param>
/// <param name="Encodings">The encodings of the pages, as text.</param>
/// <param name="GroupsWithStatistics">In how many row groups the writer wrote statistics.</param>
/// <param name="Groups">How many row groups there are.</param>
internal sealed record ColumnStats(
    long Entries,
    long? NullCount,
    string? Min,
    string? Max,
    long? Distinct,
    long CompressedBytes,
    long UncompressedBytes,
    string Codecs,
    string Encodings,
    int GroupsWithStatistics,
    int Groups)
{
    /// <summary>What a column has when its statistics could not be worked out.</summary>
    public static ColumnStats Unavailable { get; } = new(0, null, null, null, null, 0, 0, string.Empty, string.Empty, 0, 0);

    /// <summary>The statistics as lines of text, with the whole of the smallest and the largest value.</summary>
    public string Describe(ColumnDescription column)
    {
        var lines = new List<string> { column.Name, column.TypeText };
        lines.Add($"values: {Humanize.Count(Entries)}" + (NullCount is { } nulls ? $", nulls: {Humanize.Count(nulls)}" : string.Empty));
        lines.Add($"min: {Min ?? "—"}");
        lines.Add($"max: {Max ?? "—"}");
        if (Distinct is { } distinct)
        {
            lines.Add($"distinct: {Humanize.Count(distinct)}");
        }

        lines.Add($"stored: {Humanize.Bytes(CompressedBytes)} ({Humanize.Bytes(UncompressedBytes)} uncompressed) · {Codecs} · {Encodings}");
        lines.Add($"statistics in {GroupsWithStatistics} of {Groups} row groups");
        return string.Join(Environment.NewLine, lines);
    }

    /// <summary>Works out the statistics of a column from the metadata of the file.</summary>
    public static ColumnStats Compute(ParquetFileReader file, ColumnDescription column)
    {
        long entries = 0;
        long compressed = 0;
        long uncompressed = 0;
        long nulls = 0;
        bool nullsKnown = true;
        int withStatistics = 0;
        long? distinct = null;
        object? min = null;
        object? max = null;
        bool boundsKnown = true;
        var codecs = new SortedSet<string>(StringComparer.Ordinal);
        var encodings = new SortedSet<string>(StringComparer.Ordinal);

        for (int group = 0; group < file.RowGroupCount; group++)
        {
            var chunk = file.Metadata.RowGroups[group].Columns[column.Index];
            var meta = chunk.MetaData;
            if (meta is null)
            {
                boundsKnown = false;
                nullsKnown = false;
                continue;
            }

            entries += meta.NumValues;
            compressed += meta.TotalCompressedSize;
            uncompressed += meta.TotalUncompressedSize;
            codecs.Add(CodecName(meta.Codec));

            // The encodings of the levels are not what a person asks about.
            encodings.UnionWith(meta.Encodings.Where(encoding => encoding is not (ParquetEncoding.Rle or ParquetEncoding.BitPacked)).Select(EncodingName));

            var statistics = file.OpenRowGroup(group).GetStatistics(column.Index);
            if (statistics is null)
            {
                boundsKnown = false;
                nullsKnown = false;
                continue;
            }

            withStatistics++;
            distinct = file.RowGroupCount == 1 ? meta.Statistics?.DistinctCount : null;
            if (statistics.NullCount is { } count)
            {
                nulls += count;
            }
            else
            {
                nullsKnown = false;
            }

            (min, max, boundsKnown) = Merge(column, statistics, min, max, boundsKnown);
        }

        bool anyBound = min is not null && max is not null && boundsKnown;
        return new ColumnStats(
            entries,
            nullsKnown ? nulls : null,
            anyBound ? ShowBound(column, min!) : null,
            anyBound ? ShowBound(column, max!) : null,
            distinct,
            compressed,
            uncompressed,
            string.Join(", ", codecs),
            string.Join(", ", encodings),
            withStatistics,
            file.RowGroupCount);
    }

    private static (object? Min, object? Max, bool Known) Merge(ColumnDescription column, ColumnStatistics statistics, object? min, object? max, bool known)
    {
        if (statistics.Min is null || statistics.Max is null)
        {
            // A row group of only nulls has no bounds, which is no reason to give up on the others.
            return (min, max, known && (statistics.NullCount is not null));
        }

        return (
            min is null || Compare(column.Format, statistics.Min, min) < 0 ? statistics.Min : min,
            max is null || Compare(column.Format, statistics.Max, max) > 0 ? statistics.Max : max,
            known);
    }

    /// <summary>Compares two bounds as the column defines the order: unsigned numbers as unsigned, decimals by value, text and binary by their bytes.</summary>
    internal static int Compare(ValueFormat format, object left, object right) => (left, right) switch
    {
        (int a, int b) => format.Kind == ValueKind.Unsigned ? ((uint)a).CompareTo((uint)b) : a.CompareTo(b),
        (long a, long b) => format.Kind == ValueKind.Unsigned ? ((ulong)a).CompareTo((ulong)b) : a.CompareTo(b),
        (float a, float b) => a.CompareTo(b),
        (double a, double b) => a.CompareTo(b),
        (bool a, bool b) => a.CompareTo(b),
        (byte[] a, byte[] b) when format.Kind == ValueKind.Decimal => new BigInteger(a, isUnsigned: false, isBigEndian: true).CompareTo(new BigInteger(b, isUnsigned: false, isBigEndian: true)),
        (byte[] a, byte[] b) => a.AsSpan().SequenceCompareTo(b),
        _ => 0,
    };

    private static string ShowBound(ColumnDescription column, object value) => value switch
    {
        int number => column.Format.Format(number),
        long number => column.Format.Format(number),
        float number => NoNegativeZero(ValueFormat.Format(number)),
        double number => NoNegativeZero(ValueFormat.Format(number)),
        bool flag => ValueFormat.Format(flag),
        byte[] bytes => column.Format.Format(bytes, 64),
        _ => value.ToString() ?? string.Empty,
    };

    /// <summary>Writers store -0 as the smallest value when a column has a zero, so that the bound is below every zero; a person reads 0.</summary>
    private static string NoNegativeZero(string number) => number == "-0" ? "0" : number;

    private static string CodecName(CompressionCodec codec) => codec switch
    {
        CompressionCodec.Lz4Raw => "LZ4_RAW",
        _ => codec.ToString().ToUpperInvariant(),
    };

    private static string EncodingName(ParquetEncoding encoding) => encoding switch
    {
        ParquetEncoding.RleDictionary or ParquetEncoding.PlainDictionary => "DICT",
        ParquetEncoding.DeltaBinaryPacked => "DELTA",
        ParquetEncoding.DeltaLengthByteArray => "DELTA_LEN",
        ParquetEncoding.DeltaByteArray => "DELTA_BYTES",
        ParquetEncoding.ByteStreamSplit => "BYTE_SPLIT",
        _ => encoding.ToString().ToUpperInvariant(),
    };
}
