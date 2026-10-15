namespace WaterMeterServer.Protocol;

public static class MeterIdentificationPayloadParser
{
    public const int PayloadLengthB064 = 6;

    public static string ParseB064(ReadOnlySpan<byte> payload)
    {
        if (payload.Length != PayloadLengthB064)
            throw new ArgumentException(
                $"B064 payload must be exactly {PayloadLengthB064} bytes.", nameof(payload));

        Span<char> digits = stackalloc char[PayloadLengthB064 * 2];
        for (int index = 0; index < payload.Length; index++)
        {
            byte value = payload[index];
            int high = value >> 4;
            int low = value & 0x0F;
            if (high > 9 || low > 9)
                throw new ArgumentException("B064 payload contains an invalid BCD digit.", nameof(payload));

            digits[index * 2] = (char)('0' + high);
            digits[index * 2 + 1] = (char)('0' + low);
        }

        return new string(digits);
    }
}
