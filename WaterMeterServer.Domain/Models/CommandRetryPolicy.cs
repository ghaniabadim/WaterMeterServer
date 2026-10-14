using WaterMeterServer.Domain.Constants;
using WaterMeterServer.Domain.Entities;

namespace WaterMeterServer.Domain.Models;

public static class CommandRetryPolicy
{
    public const int MaximumAttempts = 4;
    public static readonly TimeSpan RetryInterval = TimeSpan.FromSeconds(30);
    public static readonly TimeSpan QueueLifetime = TimeSpan.FromMinutes(10);

    // Read operations are safe to repeat. Writes may have been applied even when their response was lost.
    public static bool CanRetry(byte functionCode, int completedAttempts) =>
        completedAttempts > 0 && completedAttempts < MaximumAttempts && functionCode is
            ProtocolConstants.FunCodeReadData or
            ProtocolConstants.FunCodeReadRecordsByTime or
            ProtocolConstants.FunCodeReadRecentRecords;

    public static DeviceCommandStatus? GetExpiredStatus(
        bool wasSent,
        byte functionCode,
        int completedAttempts)
    {
        if (!wasSent)
            return DeviceCommandStatus.QueueExpired;

        return CanRetry(functionCode, completedAttempts)
            ? null
            : DeviceCommandStatus.Timeout;
    }
}
