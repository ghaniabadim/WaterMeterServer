namespace WaterMeterServer.Domain.Entities;

public static class FirmwareUpgradePolicy
{
    public static readonly TimeSpan InactivityThreshold = TimeSpan.FromMinutes(10);
    public static readonly TimeSpan OperationDeadline = TimeSpan.FromHours(24);

    public static bool IsActive(FirmwareUpgradeRequest request) =>
        request.State is not UpgradeState.Completed and not UpgradeState.Failed;

    public static bool HasExceededOperationDeadline(FirmwareUpgradeRequest request, DateTime utcNow) =>
        utcNow.ToUniversalTime() - request.CreatedAt.ToUniversalTime() >= OperationDeadline;

    public static bool HasBeenInactive(FirmwareUpgradeRequest request, DateTime utcNow) =>
        request.LastUpdatedAt.HasValue &&
        utcNow.ToUniversalTime() - request.LastUpdatedAt.Value.ToUniversalTime() >= InactivityThreshold;

    public static void Expire(FirmwareUpgradeRequest request, DateTime utcNow)
    {
        request.State = UpgradeState.Failed;
        request.LastErrorMessage =
            $"Firmware upgrade exceeded its {OperationDeadline.TotalHours:0}-hour operation deadline.";
        request.LastUpdatedAt = utcNow.ToUniversalTime();
    }
}
