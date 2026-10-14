using System.Buffers.Binary;
using System.Security.Cryptography;
using NodaTime;

namespace WaterMeterServer.Protocol;

public static class ReportIdentity
{
    public static string Create(
        long deviceId,
        ushort objectId,
        ReadOnlySpan<byte> payload,
        Instant? reportTime = null,
        int discriminator = 0)
    {
        Span<byte> prefix = stackalloc byte[22];
        BinaryPrimitives.WriteInt64BigEndian(prefix, deviceId);
        BinaryPrimitives.WriteUInt16BigEndian(prefix[8..], objectId);
        BinaryPrimitives.WriteInt64BigEndian(prefix[10..], reportTime?.ToUnixTimeTicks() ?? long.MinValue);
        BinaryPrimitives.WriteInt32BigEndian(prefix[18..], discriminator);

        using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        hash.AppendData(prefix);
        hash.AppendData(payload);
        return Convert.ToHexString(hash.GetHashAndReset());
    }
}
