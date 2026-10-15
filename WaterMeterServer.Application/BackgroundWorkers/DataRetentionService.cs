using Microsoft.EntityFrameworkCore;
using NodaTime;
using WaterMeterServer.Infrastructure.Persistence;

namespace WaterMeterServer.Application.BackgroundWorkers;

public sealed record RetentionRunResult(
    int SystemEventLogs,
    int CommunicationLogs,
    int TelemetryRecords,
    int RawRecords,
    int DailyFrozenLogs,
    int AlarmStatusLogs)
{
    public int TotalDeleted => SystemEventLogs + CommunicationLogs + TelemetryRecords +
                               RawRecords + DailyFrozenLogs + AlarmStatusLogs;
}

public static class DataRetentionService
{
    public static async Task<RetentionRunResult> RunOnceAsync(
        WaterMeterDbContext db,
        RetentionOptions options,
        Instant now,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(db);
        ArgumentNullException.ThrowIfNull(options);
        options.Validate();
        if (!options.Enabled) return new(0, 0, 0, 0, 0, 0);

        var systemCutoff = now.Minus(Duration.FromDays(options.SystemEventLogDays)).ToDateTimeUtc();
        var communicationCutoff = now.Minus(Duration.FromDays(options.CommunicationLogDays)).ToDateTimeUtc();
        var telemetryCutoff = now.Minus(Duration.FromDays(options.TelemetryRecordDays));
        var rawRecordCutoff = now.Minus(Duration.FromDays(options.RawRecordDays));
        var frozenCutoff = now.Minus(Duration.FromDays(options.DailyFrozenLogDays));
        var alarmCutoff = now.Minus(Duration.FromDays(options.AlarmStatusLogDays));

        var systemLogs = options.SystemEventLogDays == 0 ? 0 : await DeleteBatchesAsync(
            db.SystemEventLogs.Where(x => x.Timestamp < systemCutoff).OrderBy(x => x.Timestamp), options.BatchSize, cancellationToken);
        var communicationLogs = options.CommunicationLogDays == 0 ? 0 : await DeleteBatchesAsync(
            db.CommunicationLogs.Where(x => x.Timestamp < communicationCutoff).OrderBy(x => x.Timestamp), options.BatchSize, cancellationToken);
        var telemetry = options.TelemetryRecordDays == 0 ? 0 : await DeleteBatchesAsync(
            db.TelemetryRecords.Where(x => x.RecordedAt < telemetryCutoff).OrderBy(x => x.RecordedAt), options.BatchSize, cancellationToken);
        var rawRecords = options.RawRecordDays == 0 ? 0 : await DeleteBatchesAsync(
            db.WaterUsageRecords.Where(x => x.ReceivedAt < rawRecordCutoff).OrderBy(x => x.ReceivedAt), options.BatchSize, cancellationToken);
        var frozenLogs = options.DailyFrozenLogDays == 0 ? 0 : await DeleteBatchesAsync(
            db.DailyFrozenLogs.Where(x => x.ReceivedAt < frozenCutoff).OrderBy(x => x.ReceivedAt), options.BatchSize, cancellationToken);
        var alarmLogs = options.AlarmStatusLogDays == 0 ? 0 : await DeleteBatchesAsync(
            db.AlarmStatusLogs.Where(x => x.Timestamp < alarmCutoff).OrderBy(x => x.Timestamp), options.BatchSize, cancellationToken);

        return new(systemLogs, communicationLogs, telemetry, rawRecords, frozenLogs, alarmLogs);
    }

    private static async Task<int> DeleteBatchesAsync<TEntity>(
        IOrderedQueryable<TEntity> expired,
        int batchSize,
        CancellationToken cancellationToken) where TEntity : class
    {
        var total = 0;
        while (true)
        {
            var deleted = await expired.Take(batchSize).ExecuteDeleteAsync(cancellationToken);
            total += deleted;
            if (deleted < batchSize) return total;
        }
    }
}
