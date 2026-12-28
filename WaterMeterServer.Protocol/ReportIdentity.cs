using System.Buffers.Binary;
using System.Security.Cryptography;
using NodaTime;

namespace WaterMeterServer.Protocol;

public static class ReportIdentity
{
    public static string CreateSessionScoped(long deviceId, ushort objectId, ReadOnlySpan<byte> payload, uint sessionId)
    {
        Span<byte> prefix = stackalloc byte[14];
        BinaryPrimitives.WriteInt64BigEndian(prefix, deviceId);
        BinaryPrimitives.WriteUInt16BigEndian(prefix[8..], objectId);
        BinaryPrimitives.WriteUInt32BigEndian(prefix[10..], sessionId);
        using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        hash.AppendData(prefix);
        hash.AppendData(payload);
        return Convert.ToHexString(hash.GetHashAndReset());
    }

    public static string Create(
        long deviceId,
        ushort objectId,
        ReadOnlySpan<byte> payload,
        Instant? reportTime = null,
        int discriminator = 0,
        uint? sessionId = null,
        byte? mid = null)
    {
        if (sessionId.HasValue != mid.HasValue)
            throw new ArgumentException("Session ID and MID must be provided together.");

        Span<byte> prefix = stackalloc byte[22];
        BinaryPrimitives.WriteInt64BigEndian(prefix, deviceId);
        BinaryPrimitives.WriteUInt16BigEndian(prefix[8..], objectId);
        BinaryPrimitives.WriteInt64BigEndian(prefix[10..], reportTime?.ToUnixTimeTicks() ?? long.MinValue);
        BinaryPrimitives.WriteInt32BigEndian(prefix[18..], discriminator);

        using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        hash.AppendData(prefix);
        if (sessionId is uint sid && mid is byte messageId)
        {
            Span<byte> frameIdentity = stackalloc byte[6];
            frameIdentity[0] = 1;
            BinaryPrimitives.WriteUInt32BigEndian(frameIdentity[1..5], sid);
            frameIdentity[5] = messageId;
            hash.AppendData(frameIdentity);
        }
        hash.AppendData(payload);
        return Convert.ToHexString(hash.GetHashAndReset());
    }

    public static string CreateChild(string parentReportId, int discriminator)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(parentReportId);
        Span<byte> child = stackalloc byte[4];
        BinaryPrimitives.WriteInt32BigEndian(child, discriminator);
        using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        hash.AppendData(Convert.FromHexString(parentReportId));
        hash.AppendData(child);
        return Convert.ToHexString(hash.GetHashAndReset());
    }
}
