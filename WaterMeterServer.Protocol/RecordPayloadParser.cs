using System.Buffers.Binary;

namespace WaterMeterServer.Protocol;

public readonly record struct MinuteUsageRecord(
    DateTime TimestampUtc,
    ulong PositiveCumulative,
    ulong ReverseCumulative,
    int InstantaneousFlow,
    byte Reserved);

public sealed record PeriodCumulativeRecord(
    int Year,
    int? Month,
    IReadOnlyList<ulong> ValuesInLiters);

public static class RecordPayloadParser
{
    public const int B06BPayloadLength = 25;
    public const int DailyCumulativePayloadLength = 250;
    public const int MonthlyCumulativePayloadLength = 97;

    public static PeriodCumulativeRecord ParseB033(ReadOnlySpan<byte> payload) =>
        ParseDailyCumulativeByMonth(payload);

    public static PeriodCumulativeRecord ParseB034(ReadOnlySpan<byte> payload) =>
        ParseDailyCumulativeByMonth(payload);

    public static PeriodCumulativeRecord ParseB035(ReadOnlySpan<byte> payload) =>
        ParseMonthlyCumulativeByYear(payload);

    public static PeriodCumulativeRecord ParseB036(ReadOnlySpan<byte> payload) =>
        ParseMonthlyCumulativeByYear(payload);

    private static PeriodCumulativeRecord ParseDailyCumulativeByMonth(ReadOnlySpan<byte> payload)
    {
        if (payload.Length != DailyCumulativePayloadLength)
            throw new ArgumentException(
                $"Daily cumulative payload must be exactly {DailyCumulativePayloadLength} bytes.", nameof(payload));

        int year = 2000 + ParseBcdByte(payload[0], "year");
        int month = ParseBcdByte(payload[1], "month");
        if (month is < 1 or > 12)
            throw new ArgumentException("Daily cumulative payload month must be in the range 1..12.", nameof(payload));

        return new PeriodCumulativeRecord(year, month, ReadCumulativeValues(payload[2..], 31));
    }

    private static PeriodCumulativeRecord ParseMonthlyCumulativeByYear(ReadOnlySpan<byte> payload)
    {
        if (payload.Length != MonthlyCumulativePayloadLength)
            throw new ArgumentException(
                $"Monthly cumulative payload must be exactly {MonthlyCumulativePayloadLength} bytes.", nameof(payload));

        int year = 2000 + ParseBcdByte(payload[0], "year");
        return new PeriodCumulativeRecord(year, null, ReadCumulativeValues(payload[1..], 12));
    }

    private static ulong[] ReadCumulativeValues(ReadOnlySpan<byte> payload, int count)
    {
        var values = new ulong[count];
        for (int index = 0; index < count; index++)
            values[index] = BinaryPrimitives.ReadUInt64BigEndian(payload.Slice(index * sizeof(ulong), sizeof(ulong)));
        return values;
    }

    private static int ParseBcdByte(byte value, string fieldName)
    {
        if ((value >> 4) > 9 || (value & 0x0F) > 9)
            throw new ArgumentException($"Period cumulative payload contains invalid BCD {fieldName}.");

        return Utils.BcdToByte(value);
    }

    public static MinuteUsageRecord ParseB06B(ReadOnlySpan<byte> payload)
    {
        if (payload.Length != B06BPayloadLength)
            throw new ArgumentException(
                $"B06B payload must be exactly {B06BPayloadLength} bytes.", nameof(payload));

        var timestamp = Utils.ParseBcdDateTimeMinute(payload[..5]);
        return new MinuteUsageRecord(
            timestamp,
            BinaryPrimitives.ReadUInt64BigEndian(payload.Slice(5, 8)),
            BinaryPrimitives.ReadUInt64BigEndian(payload.Slice(13, 8)),
            Utils.ReadInt24BigEndian(payload.Slice(21, 3)),
            payload[24]);
    }
}
