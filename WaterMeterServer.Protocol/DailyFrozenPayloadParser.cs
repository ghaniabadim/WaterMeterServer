namespace WaterMeterServer.Protocol;

public readonly record struct DailyFrozenPayload(long PositiveCumulativeRaw, long ReverseCumulativeRaw);

public static class DailyFrozenPayloadParser
{
    public const int PayloadLength = 10;

    public static DailyFrozenPayload ParseB05C(ReadOnlySpan<byte> payload)
    {
        if (payload.Length != PayloadLength)
            throw new ArgumentException($"B05C payload must be exactly {PayloadLength} bytes.", nameof(payload));

        return new DailyFrozenPayload(
            Utils.ReadUint40BigEndian(payload[..5]),
            Utils.ReadUint40BigEndian(payload[5..]));
    }
}
