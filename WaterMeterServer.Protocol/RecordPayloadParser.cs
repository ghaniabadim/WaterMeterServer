using System.Buffers.Binary;

namespace WaterMeterServer.Protocol;

public readonly record struct MinuteUsageRecord(
    DateTime TimestampUtc,
    ulong PositiveCumulative,
    ulong ReverseCumulative,
    int InstantaneousFlow,
    byte Reserved);

public static class RecordPayloadParser
{
    public const int B06BPayloadLength = 25;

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
