using System.Globalization;
using System.Numerics;
using System.Text;
using System.Text.Unicode;
using ParquetNeo.Metadata;
using ParquetNeo.Schema;

namespace ParquetNeo.Gui.Data;

/// <summary>What the stored values of a column mean, which decides how they are shown.</summary>
internal enum ValueKind
{
    Plain,
    Unsigned,
    Date,
    Time,
    Timestamp,
    Decimal,
    Text,
    Uuid,
    Float16,
    Interval,
    Binary,
    Int96,
}

/// <summary>
/// Shows the values of a column as text, from the values as they are stored (an <see cref="int"/> of days for a date, the bytes of a
/// decimal, ...): the chunks of a column keep those and not objects, so that they take little memory, and a value is made into text
/// only when a cell that shows it is drawn.
/// </summary>
internal sealed class ValueFormat
{
    /// <summary>Most characters of a value that are shown in a cell, so that a huge value does not make a huge string.</summary>
    public const int CellChars = 256;

    /// <summary>The first bytes of a value that are looked at, to show text.</summary>
    private const int MaxTextBytes = 4 * 1024;

    private const long UnixEpochTicks = 621_355_968_000_000_000L;
    private const int UnixEpochDayNumber = 719_162;

    private ValueFormat(PrimitiveNode node, ValueKind kind, TimeUnit unit, bool utc, int scale, int precision)
    {
        Node = node;
        Kind = kind;
        Unit = unit;
        IsUtc = utc;
        Scale = scale;
        Precision = precision;
    }

    public PrimitiveNode Node { get; }

    public ValueKind Kind { get; }

    public TimeUnit Unit { get; }

    public bool IsUtc { get; }

    public int Scale { get; }

    public int Precision { get; }

    /// <summary>How the values of a column are shown.</summary>
    public static ValueFormat For(PrimitiveNode node)
    {
        ArgumentNullException.ThrowIfNull(node);
        if (node.Type == PhysicalType.Int96)
        {
            return new ValueFormat(node, ValueKind.Int96, TimeUnit.Nanos, utc: false, 0, 0);
        }

        var logical = node.LogicalType;
        return logical?.Kind switch
        {
            LogicalTypeKind.String or LogicalTypeKind.Enum or LogicalTypeKind.Json => new ValueFormat(node, ValueKind.Text, default, utc: false, 0, 0),
            LogicalTypeKind.Bson => new ValueFormat(node, ValueKind.Binary, default, utc: false, 0, 0),
            LogicalTypeKind.Uuid => new ValueFormat(node, ValueKind.Uuid, default, utc: false, 0, 0),
            LogicalTypeKind.Float16 => new ValueFormat(node, ValueKind.Float16, default, utc: false, 0, 0),
            LogicalTypeKind.Date => new ValueFormat(node, ValueKind.Date, default, utc: false, 0, 0),
            LogicalTypeKind.Time => new ValueFormat(node, ValueKind.Time, logical.Unit, logical.IsAdjustedToUtc, 0, 0),
            LogicalTypeKind.Timestamp => new ValueFormat(node, ValueKind.Timestamp, logical.Unit, logical.IsAdjustedToUtc, 0, 0),
            LogicalTypeKind.Decimal => new ValueFormat(node, ValueKind.Decimal, default, utc: false, logical.Scale, logical.Precision),
            LogicalTypeKind.Integer when !logical.IsSigned => new ValueFormat(node, ValueKind.Unsigned, default, utc: false, 0, 0),
            _ => FromConverted(node),
        };
    }

    /// <summary>The columns that a legacy annotation says something about and a logical type does not.</summary>
    private static ValueFormat FromConverted(PrimitiveNode node)
    {
        if (node.ConvertedType == ConvertedType.Interval)
        {
            return new ValueFormat(node, ValueKind.Interval, default, utc: false, 0, 0);
        }

        if (node.Type is PhysicalType.ByteArray or PhysicalType.FixedLenByteArray)
        {
            return new ValueFormat(node, ValueKind.Binary, default, utc: false, 0, 0);
        }

        return new ValueFormat(node, ValueKind.Plain, default, utc: false, 0, 0);
    }

    /// <summary>The type of a column, as a short description: the stored type and what it stands for.</summary>
    public string Describe()
    {
        string stored = Node.Type switch
        {
            PhysicalType.FixedLenByteArray => $"FIXED({Node.TypeLength})",
            PhysicalType.ByteArray => "BYTES",
            PhysicalType.Int96 => "INT96",
            _ => Node.Type.ToString().ToUpperInvariant(),
        };
        string meaning = Kind switch
        {
            ValueKind.Text => Node.LogicalType?.Kind switch
            {
                LogicalTypeKind.Json => "JSON",
                LogicalTypeKind.Enum => "ENUM",
                _ => "STRING",
            },
            ValueKind.Unsigned => $"UINT{Node.LogicalType?.BitWidth}",
            ValueKind.Date => "DATE",
            ValueKind.Time => $"TIME({UnitName(Unit)}{(IsUtc ? ", UTC" : string.Empty)})",
            ValueKind.Timestamp => $"TIMESTAMP({UnitName(Unit)}{(IsUtc ? ", UTC" : string.Empty)})",
            ValueKind.Decimal => $"DECIMAL({Precision},{Scale})",
            ValueKind.Uuid => "UUID",
            ValueKind.Float16 => "FLOAT16",
            ValueKind.Interval => "INTERVAL",
            ValueKind.Int96 => "TIMESTAMP(INT96)",
            ValueKind.Binary when Node.LogicalType?.Kind == LogicalTypeKind.Bson => "BSON",
            _ => string.Empty,
        };
        return meaning.Length == 0 ? stored : $"{stored} · {meaning}";
    }

    public string Format(int value) => Kind switch
    {
        ValueKind.Unsigned => ((uint)value).ToString(CultureInfo.InvariantCulture),
        ValueKind.Date => FormatDate(value),
        ValueKind.Time => FormatTime(value),
        ValueKind.Decimal => FormatDecimal(new BigInteger(value)),
        _ => value.ToString(CultureInfo.InvariantCulture),
    };

    public string Format(long value) => Kind switch
    {
        ValueKind.Unsigned => ((ulong)value).ToString(CultureInfo.InvariantCulture),
        ValueKind.Time => FormatTime(value),
        ValueKind.Timestamp => FormatTimestamp(value),
        ValueKind.Int96 => FormatTicks(value, 7),
        ValueKind.Decimal => FormatDecimal(new BigInteger(value)),
        _ => value.ToString(CultureInfo.InvariantCulture),
    };

    public static string Format(float value) => value.ToString("R", CultureInfo.InvariantCulture);

    public static string Format(double value) => value.ToString("R", CultureInfo.InvariantCulture);

    public static string Format(bool value) => value ? "true" : "false";

    /// <summary>A value that is a sequence of bytes.</summary>
    public string Format(ReadOnlySpan<byte> value, int maxChars = CellChars)
    {
        switch (Kind)
        {
            case ValueKind.Decimal:
                return value.IsEmpty ? string.Empty : FormatDecimal(new BigInteger(value, isUnsigned: false, isBigEndian: true));
            case ValueKind.Uuid when value.Length == 16:
                return new Guid(value, bigEndian: true).ToString();
            case ValueKind.Float16 when value.Length == 2:
                return BitConverter.ToHalf(value).ToString("R", CultureInfo.InvariantCulture);
            case ValueKind.Interval when value.Length == 12:
                return $"{BitConverter.ToUInt32(value)}M {BitConverter.ToUInt32(value[4..])}d {BitConverter.ToUInt32(value[8..])}ms";
            case ValueKind.Text:
                return Text(value, maxChars);
            case ValueKind.Binary or ValueKind.Plain:
                return LooksLikeText(value) ? Text(value, maxChars) : Hex(value, maxChars);
            default:
                return Hex(value, maxChars);
        }
    }

    /// <summary>Whether bytes are text that a person can read: valid UTF-8 with no control characters but the white space.</summary>
    private static bool LooksLikeText(ReadOnlySpan<byte> value)
    {
        var head = value.Length > MaxTextBytes ? value[..MaxTextBytes] : value;
        if (head.IsEmpty)
        {
            return true;
        }

        // The head may end inside a character; what matters is that what is before it is valid.
        if (!Utf8.IsValid(head) && !(value.Length > MaxTextBytes && Utf8.IsValid(head[..^3])))
        {
            return false;
        }

        foreach (byte b in head)
        {
            if (b < 0x20 && b is not (0x09 or 0x0A or 0x0D))
            {
                return false;
            }
        }

        return true;
    }

    private static string Text(ReadOnlySpan<byte> value, int maxChars)
    {
        bool cut = value.Length > MaxTextBytes;
        string text = Encoding.UTF8.GetString(cut ? value[..MaxTextBytes] : value);
        if (text.Length > maxChars)
        {
            text = string.Concat(text.AsSpan(0, maxChars), "…");
        }
        else if (cut)
        {
            text += "…";
        }

        return OneLine(text);
    }

    /// <summary>The text with each line break and tab as a space, for a cell that has one line.</summary>
    private static string OneLine(string text) =>
        text.AsSpan().IndexOfAny('\r', '\n', '\t') < 0 ? text : text.Replace("\r\n", " ", StringComparison.Ordinal).Replace('\n', ' ').Replace('\r', ' ').Replace('\t', ' ');

    private static string Hex(ReadOnlySpan<byte> value, int maxChars)
    {
        int bytes = Math.Max(1, (maxChars - 2) / 2);
        bool cut = value.Length > bytes;
        string hex = Convert.ToHexString(cut ? value[..bytes] : value);
        return cut ? "0x" + hex + "…" : "0x" + hex;
    }

    private static string UnitName(TimeUnit unit) => unit switch
    {
        TimeUnit.Millis => "ms",
        TimeUnit.Micros => "µs",
        _ => "ns",
    };

    private static string FormatDate(int days)
    {
        int number = UnixEpochDayNumber + days;
        return number is >= 0 and <= 3_652_058 ? DateOnly.FromDayNumber(number).ToString("yyyy-MM-dd", CultureInfo.InvariantCulture) : days.ToString(CultureInfo.InvariantCulture);
    }

    /// <summary>A time of day, from its count of the unit since midnight.</summary>
    private string FormatTime(long value)
    {
        long nanos = value * UnitNanos(Unit);
        if (nanos is < 0 or >= 86_400_000_000_000L)
        {
            return value.ToString(CultureInfo.InvariantCulture);
        }

        long seconds = nanos / 1_000_000_000L;
        string clock = $"{seconds / 3600:00}:{seconds / 60 % 60:00}:{seconds % 60:00}";
        return clock + Fraction(nanos % 1_000_000_000L, Unit) + (IsUtc ? "Z" : string.Empty);
    }

    /// <summary>A moment, from its count of the unit since 1970-01-01.</summary>
    private string FormatTimestamp(long value)
    {
        long perSecond = 1_000_000_000L / UnitNanos(Unit);
        long seconds = Math.DivRem(value, perSecond, out long rest);
        if (rest < 0)
        {
            seconds--;
            rest += perSecond;
        }

        // Years 1 to 9999: more or less than that, the ticks would not fit a long, and would wrap around into a date that is wrong.
        if (seconds is < -62_135_596_800L or > 253_402_300_799L)
        {
            return value.ToString(CultureInfo.InvariantCulture);
        }

        var moment = new DateTime(UnixEpochTicks + (seconds * TimeSpan.TicksPerSecond), DateTimeKind.Utc);
        return moment.ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture) + Fraction(rest * UnitNanos(Unit), Unit) + (IsUtc ? "Z" : string.Empty);
    }

    /// <summary>A moment from a count of ticks (100 nanoseconds) of the calendar, as an INT96 is read.</summary>
    private static string FormatTicks(long ticks, int digits) =>
        ticks is >= 0 and <= 3_155_378_975_999_999_999L
            ? new DateTime(ticks, DateTimeKind.Utc).ToString("yyyy-MM-dd HH:mm:ss." + new string('f', digits - 1), CultureInfo.InvariantCulture)
            : ticks.ToString(CultureInfo.InvariantCulture);

    private static long UnitNanos(TimeUnit unit) => unit switch
    {
        TimeUnit.Millis => 1_000_000L,
        TimeUnit.Micros => 1_000L,
        _ => 1L,
    };

    /// <summary>The digits after the seconds that the unit has: three for milliseconds, six for microseconds, nine for nanoseconds.</summary>
    private static string Fraction(long nanos, TimeUnit unit)
    {
        int digits = unit switch
        {
            TimeUnit.Millis => 3,
            TimeUnit.Micros => 6,
            _ => 9,
        };
        return "." + (nanos / (long)Math.Pow(10, 9 - digits)).ToString(CultureInfo.InvariantCulture).PadLeft(digits, '0');
    }

    /// <summary>A decimal from its unscaled value, with the scale of the column, exactly.</summary>
    private string FormatDecimal(BigInteger unscaled)
    {
        string digits = BigInteger.Abs(unscaled).ToString(CultureInfo.InvariantCulture);
        string sign = unscaled.Sign < 0 ? "-" : string.Empty;
        if (Scale <= 0)
        {
            return sign + digits + new string('0', Math.Max(0, -Scale));
        }

        digits = digits.PadLeft(Scale + 1, '0');
        return $"{sign}{digits[..^Scale]}.{digits[^Scale..]}";
    }
}
