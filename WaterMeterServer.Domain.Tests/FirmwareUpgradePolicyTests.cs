using WaterMeterServer.Domain.Entities;

namespace WaterMeterServer.Domain.Tests;

public sealed class FirmwareUpgradePolicyTests
{
    [Fact]
    public void Inactivity_does_not_expire_an_operation_before_its_final_deadline()
    {
        var now = DateTime.UtcNow;
        var request = new FirmwareUpgradeRequest
        {
            CreatedAt = now.AddHours(-1),
            LastUpdatedAt = now.AddMinutes(-11)
        };

        Assert.True(FirmwareUpgradePolicy.HasBeenInactive(request, now));
        Assert.False(FirmwareUpgradePolicy.HasExceededOperationDeadline(request, now));
        Assert.True(FirmwareUpgradePolicy.IsActive(request));
    }

    [Fact]
    public void Operation_expires_at_the_24_hour_deadline()
    {
        var now = DateTime.UtcNow;
        var request = new FirmwareUpgradeRequest { CreatedAt = now.AddHours(-24) };

        Assert.True(FirmwareUpgradePolicy.HasExceededOperationDeadline(request, now));
        FirmwareUpgradePolicy.Expire(request, now);

        Assert.Equal(UpgradeState.Failed, request.State);
        Assert.Contains("24-hour operation deadline", request.LastErrorMessage);
        Assert.False(FirmwareUpgradePolicy.IsActive(request));
    }
}
