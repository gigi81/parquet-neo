using System.Buffers;
using System.Globalization;
using System.Numerics;
using System.Text;
using ParquetNeo.Statistics;

namespace ParquetNeo.Gui.Data;

/// <summary>Compares a value that is a sequence of bytes with what a condition asks for: below (-1), equal (0), above (1) or, for numbers, neither (2).</summary>
internal delegate int ByteCompare(ReadOnlySpan<byte> value);

/// <summary>Asks a value that is a sequence of bytes whether it holds a condition.</summary>
internal delegate bool ByteTest(ReadOnlySpan<byte> value);

/// <summary>
/// A condition with its value read as the column stores values (the days of a date, the unscaled number of a decimal, the bytes of a
/// string, ...), so that it is asked of the stored values, without making any of them text or an object.
/// </summary>
internal sealed class CompiledCondition
{
    /// <summary>What a comparison says of two numbers one of which is not a number.</summary>
    private const int Unordered = 2;

    private const long UnixEpochTicks = 621_355_968_000_000_000L;

    private Func<int, int>? _int;
    private Func<long, int>? _long;
    private Func<double, int>? _double;
    private Func<bool, int>? _bool;
    private ByteCompare? _bytes;
    private ByteTest? _byteTest;

    /// <summary>Whether the minimum and the maximum of a row group are enough to tell that no row of it holds the condition.</summary>
    private bool _usesBounds;

    private CompiledCondition(ColumnDescription column, FilterOperator filterOperator)
    {
        Column = column;
        Operator = filterOperator;
    }

    public ColumnDescription Column { get; }

    public FilterOperator Operator { get; }

    /// <summary>Whether the condition is the opposite of another one: <i>not equal</i> of <i>equal</i>, <i>does not contain</i> of <i>contains</i>.</summary>
    public bool Negated => Operator is FilterOperator.NotEqualTo or FilterOperator.NotContains;

    private FilterOperator Positive => Operator switch
    {
        FilterOperator.NotEqualTo => FilterOperator.EqualTo,
        FilterOperator.NotContains => FilterOperator.Contains,
        _ => Operator,
    };

    /// <summary>Reads the value of a condition. See <see cref="FilterCondition.TryCompile"/>.</summary>
    internal static bool TryCreate(FilterCondition condition, bool matchCase, out CompiledCondition? compiled, out string? error)
    {
        compiled = null;
        error = null;
        var column = condition.Column;
        if (!FilterOperators.For(column).Contains(condition.Operator))
        {
            error = $"“{FilterOperators.Label(condition.Operator)}” does not apply to this column";
            return false;
        }

        var result = new CompiledCondition(column, condition.Operator);
        if (FilterOperators.IsNullTest(condition.Operator))
        {
            compiled = result;
            return true;
        }

        if (condition.Value.Length == 0)
        {
            // Nothing is asked of the column yet.
            return false;
        }

        string value = column.Format.Kind is ValueKind.Text or ValueKind.Binary ? condition.Value : condition.Value.Trim();
        error = result.Parse(value, matchCase);
        if (error is not null)
        {
            return false;
        }

        result._usesBounds = result.Positive is FilterOperator.EqualTo or FilterOperator.LessThan or FilterOperator.LessThanOrEqual or FilterOperator.GreaterThan or FilterOperator.GreaterThanOrEqual
                             && !result.Negated
                             && !(column.Format.Kind == ValueKind.Text && !matchCase);
        compiled = result;
        return true;
    }

    /// <summary>The condition, asked of the entries of a chunk: whether the entry (not null) holds it, before the condition is turned around if it says <i>not</i>.</summary>
    public Func<int, bool> Bind(IValueStore store)
    {
        var positive = Positive;
        switch (store)
        {
            case Int32Values values when _int is { } compare:
                var ints = values.Values;
                return entry => Holds(positive, compare(ints[entry]));
            case Int64Values values when _long is { } compare:
                var longs = values.Values;
                return entry => Holds(positive, compare(longs[entry]));
            case SingleValues values when _double is { } compare:
                var singles = values.Values;
                return entry => Holds(positive, compare(singles[entry]));
            case DoubleValues values when _double is { } compare:
                var doubles = values.Values;
                return entry => Holds(positive, compare(doubles[entry]));
            case BooleanValues values when _bool is { } compare:
                var flags = values.Values;
                return entry => Holds(positive, compare(flags[entry]));
            case IByteValues values when _byteTest is { } test:
                return entry => test(values.At(entry));
            case IByteValues values when _bytes is { } compare:
                return entry => Holds(positive, compare(values.At(entry)));
            default:
                return _ => false;
        }
    }

    /// <summary>
    /// Whether a row group may have rows that hold the condition, from the statistics of the column in it: <c>false</c> only when they say
    /// that none does, so that the row group need not be read.
    /// </summary>
    public bool MayMatch(ColumnStatistics? statistics)
    {
        if (Operator == FilterOperator.IsNull && !Column.IsOptional)
        {
            return false;
        }

        if (statistics is null)
        {
            return true;
        }

        if (Operator == FilterOperator.IsNull)
        {
            return Column.IsRepeated || statistics.NullCount is null or > 0;
        }

        if (!_usesBounds || statistics.Min is null || statistics.Max is null)
        {
            return true;
        }

        if (Order(statistics.Min) is not { } low || Order(statistics.Max) is not { } high || low == Unordered || high == Unordered)
        {
            return true;
        }

        return Positive switch
        {
            FilterOperator.EqualTo => low <= 0 && high >= 0,
            FilterOperator.LessThan => low < 0,
            FilterOperator.LessThanOrEqual => low <= 0,
            FilterOperator.GreaterThan => high > 0,
            FilterOperator.GreaterThanOrEqual => high >= 0,
            _ => true,
        };
    }

    private static bool Holds(FilterOperator filterOperator, int comparison)
    {
        if (comparison == Unordered)
        {
            return false;
        }

        return filterOperator switch
        {
            FilterOperator.EqualTo => comparison == 0,
            FilterOperator.LessThan => comparison < 0,
            FilterOperator.LessThanOrEqual => comparison <= 0,
            FilterOperator.GreaterThan => comparison > 0,
            FilterOperator.GreaterThanOrEqual => comparison >= 0,
            _ => false,
        };
    }

    private static int CompareNumbers(double value, double target) => double.IsNaN(value) || double.IsNaN(target) ? Unordered : value.CompareTo(target);

    private int? Order(object bound) => bound switch
    {
        int number when _int is { } compare => compare(number),
        long number when _long is { } compare => compare(number),
        float number when _double is { } compare => compare(number),
        double number when _double is { } compare => compare(number),
        bool flag when _bool is { } compare => compare(flag),
        byte[] bytes when _bytes is { } compare => compare(bytes),
        _ => null,
    };

    /// <summary>Reads the value for the kind of the column; returns what is wrong with it, or <c>null</c>.</summary>
    private string? Parse(string text, bool matchCase)
    {
        var format = Column.Format;
        return format.Kind switch
        {
            ValueKind.Plain when Column.Node.Type == PhysicalType.Boolean => ParseBoolean(text),
            ValueKind.Plain => ParsePlain(text),
            ValueKind.Unsigned => ParseUnsigned(text),
            ValueKind.Date => ParseDate(text),
            ValueKind.Time => ParseTime(text, format.Unit),
            ValueKind.Timestamp => ParseTimestamp(text, format.Unit),
            ValueKind.Int96 => ParseInt96(text),
            ValueKind.Decimal => ParseDecimal(text, format.Scale),
            ValueKind.Float16 => ParseFloat16(text),
            ValueKind.Uuid => ParseUuid(text),
            ValueKind.Text => ParseBytes(text, binary: false, matchCase),
            ValueKind.Binary => ParseBytes(text, binary: true, matchCase: true),
            _ => "this column cannot be compared",
        };
    }

    private void SetInteger(Func<long, int> compare)
    {
        _long = compare;
        _int = value => compare(value);
    }

    private string? ParsePlain(string text)
    {
        var type = Column.Node.Type;
        if (type is PhysicalType.Float or PhysicalType.Double)
        {
            if (!double.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out double number) || double.IsNaN(number))
            {
                return "not a number";
            }

            double target = type == PhysicalType.Float ? (float)number : number;
            _double = value => CompareNumbers(value, target);
            return null;
        }

        if (long.TryParse(text, NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out long whole))
        {
            SetInteger(value => value.CompareTo(whole));
            return null;
        }

        if (double.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out double fraction) && !double.IsNaN(fraction))
        {
            SetInteger(value => CompareNumbers(value, fraction));
            return null;
        }

        return "not a number";
    }

    private string? ParseUnsigned(string text)
    {
        if (!ulong.TryParse(text, NumberStyles.None, CultureInfo.InvariantCulture, out ulong target))
        {
            return "not a number from 0 up";
        }

        _long = value => ((ulong)value).CompareTo(target);
        _int = value => ((ulong)(uint)value).CompareTo(target);
        return null;
    }

    private string? ParseBoolean(string text)
    {
        bool? target = text.ToUpperInvariant() switch
        {
            "TRUE" or "T" or "1" or "YES" or "Y" => true,
            "FALSE" or "F" or "0" or "NO" or "N" => false,
            _ => null,
        };
        if (target is not { } flag)
        {
            return "true or false";
        }

        _bool = value => value.CompareTo(flag);
        return null;
    }

    private static bool TryParseMoment(string text, out DateTime moment) =>
        DateTime.TryParse(text, CultureInfo.InvariantCulture, DateTimeStyles.AdjustToUniversal | DateTimeStyles.AssumeUniversal, out moment);

    private string? ParseDate(string text)
    {
        if (!TryParseMoment(text, out var moment))
        {
            return "not a date (like 2024-01-31)";
        }

        int days = (int)((moment.Date.Ticks - UnixEpochTicks) / TimeSpan.TicksPerDay);
        SetInteger(value => value.CompareTo(days));
        return null;
    }

    private string? ParseTime(string text, TimeUnit unit)
    {
        if (!TimeSpan.TryParse(text.TrimEnd('Z', 'z'), CultureInfo.InvariantCulture, out var time) || time < TimeSpan.Zero || time >= TimeSpan.FromDays(1))
        {
            return "not a time of day (like 13:45:00)";
        }

        long target = TicksToUnit(time.Ticks, unit);
        SetInteger(value => value.CompareTo(target));
        return null;
    }

    private string? ParseTimestamp(string text, TimeUnit unit)
    {
        if (!TryParseMoment(text, out var moment))
        {
            return "not a date and time (like 2024-01-31 13:45:00)";
        }

        long target = TicksToUnit(moment.Ticks - UnixEpochTicks, unit);
        SetInteger(value => value.CompareTo(target));
        return null;
    }

    private string? ParseInt96(string text)
    {
        if (!TryParseMoment(text, out var moment))
        {
            return "not a date and time (like 2024-01-31 13:45:00)";
        }

        long target = moment.Ticks;
        SetInteger(value => value.CompareTo(target));
        return null;
    }

    /// <summary>A count of ticks (100 nanoseconds) as a count of the unit, rounded down.</summary>
    private static long TicksToUnit(long ticks, TimeUnit unit)
    {
        long perUnit = unit switch
        {
            TimeUnit.Millis => TimeSpan.TicksPerMillisecond,
            TimeUnit.Micros => 10,
            _ => 0,
        };
        if (perUnit == 0)
        {
            return ticks * 100;
        }

        long quotient = Math.DivRem(ticks, perUnit, out long rest);
        return rest < 0 ? quotient - 1 : quotient;
    }

    private string? ParseDecimal(string text, int scale)
    {
        int dot = text.IndexOf('.', StringComparison.Ordinal);
        string whole = dot < 0 ? text : text[..dot];
        string fraction = dot < 0 ? string.Empty : text[(dot + 1)..];
        if (!fraction.All(char.IsAsciiDigit) || !BigInteger.TryParse(whole + fraction, NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out var number))
        {
            return "not a number";
        }

        // The stored value is unscaled / 10^scale, the typed one number / 10^digits: both are brought to the same unit.
        int shift = fraction.Length - scale;
        var stored = shift > 0 ? BigInteger.Pow(10, shift) : BigInteger.One;
        var target = shift < 0 ? number * BigInteger.Pow(10, -shift) : number;
        if (stored.IsOne && target >= long.MinValue && target <= long.MaxValue)
        {
            long exact = (long)target;
            SetInteger(value => value.CompareTo(exact));
        }
        else
        {
            SetInteger(value => (value * stored).CompareTo(target));
        }

        _bytes = value => (new BigInteger(value, isUnsigned: false, isBigEndian: true) * stored).CompareTo(target);
        return null;
    }

    private string? ParseFloat16(string text)
    {
        if (!double.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out double target) || double.IsNaN(target))
        {
            return "not a number";
        }

        _bytes = value => value.Length == 2 ? CompareNumbers((double)BitConverter.ToHalf(value), target) : Unordered;
        return null;
    }

    private string? ParseUuid(string text)
    {
        if (!Guid.TryParse(text, out var guid))
        {
            return "not a UUID";
        }

        var target = new byte[16];
        guid.TryWriteBytes(target, bigEndian: true, out _);
        _bytes = value => Math.Sign(value.SequenceCompareTo(target));
        return null;
    }

    private string? ParseBytes(string text, bool binary, bool matchCase)
    {
        byte[] target;
        if (binary && text.StartsWith("0x", StringComparison.OrdinalIgnoreCase) && text.Length % 2 == 0 && IsHex(text.AsSpan(2)))
        {
            target = Convert.FromHexString(text.AsSpan(2));
        }
        else
        {
            target = Encoding.UTF8.GetBytes(text);
        }

        var positive = Positive;
        if (matchCase)
        {
            switch (positive)
            {
                case FilterOperator.Contains:
                    _byteTest = value => value.IndexOf(target) >= 0;
                    break;
                case FilterOperator.StartsWith:
                    _byteTest = value => value.StartsWith(target);
                    break;
                case FilterOperator.EndsWith:
                    _byteTest = value => value.EndsWith(target);
                    break;
                default:
                    _bytes = value => Math.Sign(value.SequenceCompareTo(target));
                    break;
            }

            return null;
        }

        // The case of letters does not count: values are read as text, of which the case is dropped as they are compared.
        if (positive is FilterOperator.Contains or FilterOperator.StartsWith or FilterOperator.EndsWith)
        {
            _byteTest = value => CompareChars(value, text, positive) == 1;
        }
        else
        {
            _bytes = value => CompareChars(value, text, positive);
        }

        return null;
    }

    private static bool IsHex(ReadOnlySpan<char> text)
    {
        foreach (char c in text)
        {
            if (!char.IsAsciiHexDigit(c))
            {
                return false;
            }
        }

        return true;
    }

    /// <summary>Compares a value, read as text, with a text, whatever the case: -1, 0, 1 for the order, or 1 when a test holds and 0 when it does not.</summary>
    private static int CompareChars(ReadOnlySpan<byte> value, string target, FilterOperator filterOperator)
    {
        int most = Encoding.UTF8.GetMaxCharCount(value.Length);
        char[]? rented = most <= 256 ? null : ArrayPool<char>.Shared.Rent(most);
        Span<char> buffer = rented is null ? stackalloc char[256] : rented;
        try
        {
            var chars = buffer[..Encoding.UTF8.GetChars(value, buffer)];
            return filterOperator switch
            {
                FilterOperator.Contains => chars.Contains(target, StringComparison.OrdinalIgnoreCase) ? 1 : 0,
                FilterOperator.StartsWith => chars.StartsWith(target, StringComparison.OrdinalIgnoreCase) ? 1 : 0,
                FilterOperator.EndsWith => chars.EndsWith(target, StringComparison.OrdinalIgnoreCase) ? 1 : 0,
                _ => Math.Sign(chars.CompareTo(target, StringComparison.OrdinalIgnoreCase)),
            };
        }
        finally
        {
            if (rented is not null)
            {
                ArrayPool<char>.Shared.Return(rented);
            }
        }
    }
}
