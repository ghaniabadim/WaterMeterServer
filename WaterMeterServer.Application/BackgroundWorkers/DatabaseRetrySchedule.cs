namespace WaterMeterServer.Application.BackgroundWorkers;

public static class DatabaseRetrySchedule
{
    public static TimeSpan DelayAfterFailure(int consecutiveFailures)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(consecutiveFailures);
        return TimeSpan.FromSeconds(consecutiveFailures >= 15 ? 30 : consecutiveFailures * 2);
    }
}

public interface IDatabaseRetryDelay
{
    Task DelayAsync(TimeSpan delay, CancellationToken cancellationToken);
}

public sealed class SystemDatabaseRetryDelay : IDatabaseRetryDelay
{
    public Task DelayAsync(TimeSpan delay, CancellationToken cancellationToken) =>
        Task.Delay(delay, cancellationToken);
}
