using WaterMeterServer.Application.BackgroundWorkers;

namespace WaterMeterServer.Infrastructure.Tests;

public sealed class DatabaseRetryScheduleTests
{
    [Theory]
    [InlineData(1, 2)]
    [InlineData(2, 4)]
    [InlineData(14, 28)]
    [InlineData(15, 30)]
    [InlineData(100, 30)]
    public void Delay_after_failure_grows_then_caps(int consecutiveFailures, int expectedSeconds)
    {
        Assert.Equal(TimeSpan.FromSeconds(expectedSeconds),
            DatabaseRetrySchedule.DelayAfterFailure(consecutiveFailures));
    }

    [Theory]
    [InlineData(0)]
    [InlineData(-1)]
    public void Delay_after_failure_rejects_invalid_attempt(int consecutiveFailures)
    {
        Assert.Throws<ArgumentOutOfRangeException>(
            () => DatabaseRetrySchedule.DelayAfterFailure(consecutiveFailures));
    }
}
