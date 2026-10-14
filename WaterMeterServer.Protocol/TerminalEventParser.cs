using System.Buffers.Binary;

namespace WaterMeterServer.Protocol;

public readonly record struct TerminalEventRecord(DateTime TimestampUtc, ushort EventCode, byte SubEventCode);

public static class TerminalEventParser
{
    public const int EventRecordLength = 9;
    public const int EventCount = 10;
    public const int PayloadLength = EventRecordLength * EventCount;

    public static IReadOnlyList<TerminalEventRecord> Parse70EE(ReadOnlySpan<byte> payload)
    {
        if (payload.Length != PayloadLength)
            throw new ArgumentException($"70EE payload must be exactly {PayloadLength} bytes.", nameof(payload));

        var records = new TerminalEventRecord[EventCount];
        for (int index = 0; index < records.Length; index++)
        {
            var item = payload.Slice(index * EventRecordLength, EventRecordLength);
            DateTime timestamp;
            try
            {
                timestamp = Utils.ParseBcdDateTimeMinute(item[..6]);
                int second = ParseBcdByte(item[5]);
                if (second > 59)
                    throw new ArgumentOutOfRangeException(nameof(payload), "BCD seconds must be between 00 and 59.");
                timestamp = timestamp.AddSeconds(second);
            }
            catch (ArgumentException ex)
            {
                throw new ArgumentException($"70EE event {index} has an invalid timestamp.", nameof(payload), ex);
            }

            records[index] = new TerminalEventRecord(
                timestamp,
                BinaryPrimitives.ReadUInt16BigEndian(item.Slice(6, 2)),
                item[8]);
        }

        return records;
    }

    private static int ParseBcdByte(byte value)
    {
        if ((value >> 4) > 9 || (value & 0x0F) > 9)
            throw new ArgumentException("Invalid BCD byte.");
        return (value >> 4) * 10 + (value & 0x0F);
    }
}
