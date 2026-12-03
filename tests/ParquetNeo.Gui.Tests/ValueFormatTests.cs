using ParquetNeo.Gui.Data;
using ParquetNeo.Metadata;
using ParquetNeo.Schema;

namespace ParquetNeo.Gui.Tests;

/// <summary>How the stored values of a column are shown.</summary>
public class ValueFormatTests
{
    private static ValueFormat Of(PhysicalType type, LogicalType? logical, int? length = null) =>
        ValueFormat.For(new PrimitiveNode("x", type, FieldRepetitionType.Required, logical, length));

    [Test]
    public async Task ADate_IsTheDay_AndOneOutOfRangeIsTheNumber()
    {
        var format = Of(PhysicalType.Int32, LogicalType.Date);

        await Assert.That(format.Format(0)).IsEqualTo("1970-01-01");
        await Assert.That(format.Format(19_000)).IsEqualTo(new DateOnly(1970, 1, 1).AddDays(19_000).ToString("yyyy-MM-dd"));
        await Assert.That(format.Format(-1)).IsEqualTo("1969-12-31");
        await Assert.That(format.Format(int.MaxValue)).IsEqualTo(int.MaxValue.ToString());
    }

    [Test]
    public async Task ATimestamp_ShowsTheDigitsOfItsUnit_AndZIfItIsInUtc()
    {
        await Assert.That(Of(PhysicalType.Int64, LogicalType.Timestamp(true, TimeUnit.Micros)).Format(1_700_000_000_123_456L)).IsEqualTo("2023-11-14 22:13:20.123456Z");
        await Assert.That(Of(PhysicalType.Int64, LogicalType.Timestamp(false, TimeUnit.Millis)).Format(1_700_000_000_123L)).IsEqualTo("2023-11-14 22:13:20.123");
        await Assert.That(Of(PhysicalType.Int64, LogicalType.Timestamp(true, TimeUnit.Nanos)).Format(1_000_000_001L)).IsEqualTo("1970-01-01 00:00:01.000000001Z");
    }

    [Test]
    public async Task AMomentBefore1970_IsTheMomentBefore_NotARoundedOne()
    {
        await Assert.That(Of(PhysicalType.Int64, LogicalType.Timestamp(true, TimeUnit.Millis)).Format(-1L)).IsEqualTo("1969-12-31 23:59:59.999Z");
        await Assert.That(Of(PhysicalType.Int64, LogicalType.Timestamp(true, TimeUnit.Micros)).Format(-1_000_001L)).IsEqualTo("1969-12-31 23:59:58.999999Z");
    }

    [Test]
    public async Task AMomentOutOfTheRangeOfDates_IsTheNumber()
    {
        var format = Of(PhysicalType.Int64, LogicalType.Timestamp(true, TimeUnit.Micros));

        await Assert.That(format.Format(long.MaxValue)).IsEqualTo(long.MaxValue.ToString());
        await Assert.That(format.Format(long.MinValue)).IsEqualTo(long.MinValue.ToString());
    }

    [Test]
    public async Task ATime_IsTheClock_WithTheDigitsOfItsUnit()
    {
        await Assert.That(Of(PhysicalType.Int32, LogicalType.Time(false, TimeUnit.Millis)).Format(3_723_456)).IsEqualTo("01:02:03.456");
        await Assert.That(Of(PhysicalType.Int64, LogicalType.Time(false, TimeUnit.Micros)).Format(3_723_456_789L)).IsEqualTo("01:02:03.456789");
        await Assert.That(Of(PhysicalType.Int64, LogicalType.Time(true, TimeUnit.Nanos)).Format(3_723_000_000_001L)).IsEqualTo("01:02:03.000000001Z");
        await Assert.That(Of(PhysicalType.Int32, LogicalType.Time(false, TimeUnit.Millis)).Format(-5)).IsEqualTo("-5");
    }

    [Test]
    public async Task ADecimal_HasItsScale_WhateverItIsStoredIn()
    {
        var scaled = LogicalType.Decimal(2, 9);

        await Assert.That(Of(PhysicalType.Int32, scaled).Format(12_345)).IsEqualTo("123.45");
        await Assert.That(Of(PhysicalType.Int32, scaled).Format(-5)).IsEqualTo("-0.05");
        await Assert.That(Of(PhysicalType.Int64, LogicalType.Decimal(4, 18)).Format(1L)).IsEqualTo("0.0001");
        await Assert.That(Of(PhysicalType.ByteArray, scaled).Format([0xFF, 0xFB])).IsEqualTo("-0.05");
        await Assert.That(Of(PhysicalType.FixedLenByteArray, LogicalType.Decimal(0, 10), 5).Format([0, 0, 0, 0, 42])).IsEqualTo("42");
        await Assert.That(Of(PhysicalType.Int32, LogicalType.Decimal(0, 9)).Format(7)).IsEqualTo("7");
    }

    [Test]
    public async Task AnUnsignedInteger_IsShownAsUnsigned()
    {
        await Assert.That(Of(PhysicalType.Int32, LogicalType.Integer(32, isSigned: false)).Format(-1)).IsEqualTo("4294967295");
        await Assert.That(Of(PhysicalType.Int64, LogicalType.Integer(64, isSigned: false)).Format(-1L)).IsEqualTo("18446744073709551615");
        await Assert.That(Of(PhysicalType.Int32, LogicalType.Integer(8, isSigned: true)).Format(-5)).IsEqualTo("-5");
        await Assert.That(Of(PhysicalType.Int32, null).Format(-5)).IsEqualTo("-5");
    }

    [Test]
    public async Task AUuid_AHalfFloat_AndAnInterval_AreShownAsWhatTheyAre()
    {
        var guid = Guid.Parse("00112233-4455-6677-8899-aabbccddeeff");

        await Assert.That(Of(PhysicalType.FixedLenByteArray, LogicalType.Uuid, 16).Format(guid.ToByteArray(bigEndian: true))).IsEqualTo(guid.ToString());
        await Assert.That(Of(PhysicalType.FixedLenByteArray, LogicalType.Float16, 2).Format(BitConverter.GetBytes((Half)1.5f))).IsEqualTo("1.5");
        await Assert.That(ValueFormat.Format(1.5)).IsEqualTo("1.5");
        await Assert.That(ValueFormat.Format(float.NaN)).IsEqualTo("NaN");
        await Assert.That(ValueFormat.Format(true)).IsEqualTo("true");
    }

    [Test]
    public async Task Text_IsOneLine_AndLongTextIsCut()
    {
        var format = Of(PhysicalType.ByteArray, LogicalType.String);

        await Assert.That(format.Format("héllo\nwörld\t!"u8)).IsEqualTo("héllo wörld !");
        await Assert.That(format.Format(new string('a', 1000).Select(c => (byte)c).ToArray(), 10)).IsEqualTo("aaaaaaaaaa…");
        await Assert.That(format.Format(ReadOnlySpan<byte>.Empty)).IsEqualTo(string.Empty);
    }

    [Test]
    public async Task BinaryThatIsNotAnnotated_IsTextWhenItReadsAsText_AndHexWhenItDoesNot()
    {
        var format = Of(PhysicalType.ByteArray, null);

        await Assert.That(format.Format("plain text"u8)).IsEqualTo("plain text");
        await Assert.That(format.Format([0x00, 0x01, 0x02])).IsEqualTo("0x000102");
        await Assert.That(format.Format([0xFF, 0xFE, 0x41])).IsEqualTo("0xFFFE41");
        await Assert.That(format.Format(new byte[100], 10)).IsEqualTo("0x00000000…");
    }

    [Test]
    public async Task TheTypeOfAColumn_IsDescribedByItsStoredTypeAndWhatItStandsFor()
    {
        await Assert.That(Of(PhysicalType.Int64, LogicalType.Timestamp(true, TimeUnit.Micros)).Describe()).IsEqualTo("INT64 · TIMESTAMP(µs, UTC)");
        await Assert.That(Of(PhysicalType.Int32, LogicalType.Decimal(2, 9)).Describe()).IsEqualTo("INT32 · DECIMAL(9,2)");
        await Assert.That(Of(PhysicalType.ByteArray, LogicalType.String).Describe()).IsEqualTo("BYTES · STRING");
        await Assert.That(Of(PhysicalType.FixedLenByteArray, LogicalType.Uuid, 16).Describe()).IsEqualTo("FIXED(16) · UUID");
        await Assert.That(Of(PhysicalType.Double, null).Describe()).IsEqualTo("DOUBLE");
        await Assert.That(Of(PhysicalType.Int32, LogicalType.Integer(8, isSigned: false)).Describe()).IsEqualTo("INT32 · UINT8");
        await Assert.That(Of(PhysicalType.Int96, null).Describe()).IsEqualTo("INT96 · TIMESTAMP(INT96)");
    }
}
