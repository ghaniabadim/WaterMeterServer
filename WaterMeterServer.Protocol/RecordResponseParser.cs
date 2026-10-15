using System.Buffers.Binary;

namespace WaterMeterServer.Protocol;

public sealed record ParsedRecordResponse(
    ushort RecordObjectId,
    byte RecordCount,
    bool IsRejected,
    IReadOnlyList<byte[]> Records);

public static class RecordResponseParser
{
    public const int RecordsOffset = 14;

    public static ParsedRecordResponse Parse(ReadOnlySpan<byte> decryptedData)
    {
        if (decryptedData.Length < RecordsOffset)
            throw new ArgumentException("Record response header is incomplete.", nameof(decryptedData));

        ushort objectId = BinaryPrimitives.ReadUInt16BigEndian(decryptedData.Slice(11, 2));
        byte recordCount = decryptedData[13];
        if (recordCount == byte.MaxValue)
        {
            if (decryptedData.Length != RecordsOffset)
                throw new ArgumentException("Rejected record response must not include records.", nameof(decryptedData));

            return new ParsedRecordResponse(objectId, recordCount, true, Array.Empty<byte[]>());
        }

        int recordLength = GetRecordLength(objectId);
        int expectedPayloadLength = recordCount * recordLength;
        if (decryptedData.Length != RecordsOffset + expectedPayloadLength)
            throw new ArgumentException(
                $"Record response length mismatch. Expected {expectedPayloadLength} record bytes, received {decryptedData.Length - RecordsOffset}.",
                nameof(decryptedData));

        var records = new byte[recordCount][];
        int offset = RecordsOffset;
        for (int index = 0; index < recordCount; index++)
        {
            records[index] = decryptedData.Slice(offset, recordLength).ToArray();
            switch (objectId)
            {
                case 0xB06B:
                    _ = RecordPayloadParser.ParseB06B(records[index]);
                    break;
                case 0xB033:
                    _ = RecordPayloadParser.ParseB033(records[index]);
                    break;
                case 0xB034:
                    _ = RecordPayloadParser.ParseB034(records[index]);
                    break;
                case 0xB035:
                    _ = RecordPayloadParser.ParseB035(records[index]);
                    break;
                case 0xB036:
                    _ = RecordPayloadParser.ParseB036(records[index]);
                    break;
            }
            offset += recordLength;
        }

        return new ParsedRecordResponse(objectId, recordCount, false, records);
    }

    public static int GetRecordLength(ushort recordObjectId) => recordObjectId switch
    {
        0xB06B => RecordPayloadParser.B06BPayloadLength,
        0xB033 or 0xB034 => 250,
        0xB035 or 0xB036 => 97,
        _ => throw new ArgumentException($"Unknown record object ID 0x{recordObjectId:X4}.", nameof(recordObjectId))
    };
}
