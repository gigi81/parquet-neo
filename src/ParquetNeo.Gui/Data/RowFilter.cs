namespace ParquetNeo.Gui.Data;

/// <summary>What a condition asks of the values of a column.</summary>
internal enum FilterOperator
{
    EqualTo,
    NotEqualTo,
    LessThan,
    LessThanOrEqual,
    GreaterThan,
    GreaterThanOrEqual,
    Contains,
    NotContains,
    StartsWith,
    EndsWith,
    IsNull,
    IsNotNull,
}

/// <summary>The operators, as they are shown and which a column has.</summary>
internal static class FilterOperators
{
    /// <summary>What a person reads for an operator.</summary>
    public static string Label(FilterOperator filterOperator) => filterOperator switch
    {
        FilterOperator.EqualTo => "=",
        FilterOperator.NotEqualTo => "≠",
        FilterOperator.LessThan => "<",
        FilterOperator.LessThanOrEqual => "≤",
        FilterOperator.GreaterThan => ">",
        FilterOperator.GreaterThanOrEqual => "≥",
        FilterOperator.Contains => "contains",
        FilterOperator.NotContains => "does not contain",
        FilterOperator.StartsWith => "starts with",
        FilterOperator.EndsWith => "ends with",
        FilterOperator.IsNull => "is null",
        FilterOperator.IsNotNull => "is not null",
        _ => filterOperator.ToString(),
    };

    /// <summary>Whether an operator is not asked a value: it is about the column being null.</summary>
    public static bool IsNullTest(FilterOperator filterOperator) => filterOperator is FilterOperator.IsNull or FilterOperator.IsNotNull;

    /// <summary>The operators that make sense for a column, from what its values are.</summary>
    public static IReadOnlyList<FilterOperator> For(ColumnDescription column)
    {
        ArgumentNullException.ThrowIfNull(column);
        return column.Format.Kind switch
        {
            ValueKind.Text => [.. Ordered, .. Texts, .. Nulls],
            ValueKind.Binary => [FilterOperator.EqualTo, FilterOperator.NotEqualTo, .. Texts, .. Nulls],
            ValueKind.Uuid => [FilterOperator.EqualTo, FilterOperator.NotEqualTo, .. Nulls],
            ValueKind.Interval => Nulls,
            _ when column.Node.Type == PhysicalType.Boolean => [FilterOperator.EqualTo, FilterOperator.NotEqualTo, .. Nulls],
            _ => [.. Ordered, .. Nulls],
        };
    }

    private static FilterOperator[] Ordered { get; } =
    [
        FilterOperator.EqualTo,
        FilterOperator.NotEqualTo,
        FilterOperator.LessThan,
        FilterOperator.LessThanOrEqual,
        FilterOperator.GreaterThan,
        FilterOperator.GreaterThanOrEqual,
    ];

    private static FilterOperator[] Texts { get; } = [FilterOperator.Contains, FilterOperator.NotContains, FilterOperator.StartsWith, FilterOperator.EndsWith];

    private static FilterOperator[] Nulls { get; } = [FilterOperator.IsNull, FilterOperator.IsNotNull];
}

/// <summary>One condition of a filter: a column, what is asked of it, and the value it is asked against, as it was typed.</summary>
internal sealed record FilterCondition(ColumnDescription Column, FilterOperator Operator, string Value)
{
    /// <summary>
    /// Makes the condition ready to be asked of the values of a chunk.
    /// </summary>
    /// <param name="matchCase">Whether the case of letters counts, in text.</param>
    /// <param name="compiled">The condition, or <c>null</c> when it is not complete (it has no value yet) or the value is not valid.</param>
    /// <param name="error">Why the value is not valid, or <c>null</c>.</param>
    /// <returns>Whether the condition can be applied.</returns>
    public bool TryCompile(bool matchCase, out CompiledCondition? compiled, out string? error) =>
        CompiledCondition.TryCreate(this, matchCase, out compiled, out error);
}

/// <summary>The conditions rows are shown by.</summary>
/// <param name="Conditions">The conditions.</param>
/// <param name="MatchAll">Whether a row has to hold all of them (or any one).</param>
/// <param name="MatchCase">Whether the case of letters counts when text is compared.</param>
internal sealed record RowFilter(IReadOnlyList<FilterCondition> Conditions, bool MatchAll = true, bool MatchCase = false);
