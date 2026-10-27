using System.Diagnostics.Metrics;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using NodaTime;
using WaterMeterServer.Domain.Entities;
using WaterMeterServer.Domain.Interfaces;
using WaterMeterServer.Domain.Models;
using WaterMeterServer.Infrastructure.Persistence;
using WaterMeterServer.Protocol;

namespace WaterMeterServer.Application.BackgroundWorkers;

public sealed class DurableTelemetryReportProcessor : BackgroundService
{
    private static readonly Meter Metrics = new("WaterMeterServer.TelemetryReports", "1.0.0");
    private static readonly Counter<long> RetryCounter = Metrics.CreateCounter<long>("telemetry.reports.db.retry");
    private static readonly Histogram<double> PersistenceLatency = Metrics.CreateHistogram<double>("telemetry.reports.db.persist.ms", "ms");
    private static int _pipelineDegraded;
    private static readonly ObservableGauge<int> PipelineDegraded = Metrics.CreateObservableGauge(
        "telemetry.reports.pipeline.degraded", () => Volatile.Read(ref _pipelineDegraded));
    private readonly IDurableTelemetryReportBuffer _buffer;
    private readonly IServiceScopeFactory _scopeFactory;
    private readonly ILogger<DurableTelemetryReportProcessor> _logger;
    private readonly IDatabaseRetryDelay _retryDelay;

    public DurableTelemetryReportProcessor(
        IDurableTelemetryReportBuffer buffer,
        IServiceScopeFactory scopeFactory,
        ILogger<DurableTelemetryReportProcessor> logger,
        IDatabaseRetryDelay? retryDelay = null)
    {
        _buffer = buffer;
        _scopeFactory = scopeFactory;
        _logger = logger;
        _retryDelay = retryDelay ?? new SystemDatabaseRetryDelay();
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        var attempt = 0;
        while (!stoppingToken.IsCancellationRequested)
        {
            try
            {
                var reports = await _buffer.PopReportsAsync(100, stoppingToken);
                using var scope = _scopeFactory.CreateScope();
                var db = scope.ServiceProvider.GetRequiredService<WaterMeterDbContext>();
                await PersistBatchAsync(db, reports, stoppingToken);
                await _buffer.AcknowledgeAsync(reports, stoppingToken);
                Volatile.Write(ref _pipelineDegraded, 0);
                attempt = 0;
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
            {
                break;
            }
            catch (Exception ex)
            {
                Volatile.Write(ref _pipelineDegraded, 1);
                RetryCounter.Add(1);
                attempt = Math.Min(attempt + 1, 15);
                _logger.LogError(ex, "Telemetry report batch remains in the durable spool; persistence failed.");
                try
                {
                    await _retryDelay.DelayAsync(
                        DatabaseRetrySchedule.DelayAfterFailure(attempt),
                        stoppingToken);
                }
                catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
                {
                    break;
                }
            }
        }
    }

    public async Task PersistBatchAsync(
        WaterMeterDbContext db,
        DurableTelemetryReport[] reports,
        CancellationToken cancellationToken)
    {
        var started = System.Diagnostics.Stopwatch.GetTimestamp();
        await using var transaction = await db.Database.BeginTransactionAsync(cancellationToken);
        foreach (var report in reports)
        {
            cancellationToken.ThrowIfCancellationRequested();
            switch (report.ObjectId)
            {
                case 0xB064:
                    await PersistIdentificationAsync(db, report, cancellationToken);
                    break;
                case 0xB05C:
                    await PersistDailyFrozenAsync(db, report, cancellationToken);
                    break;
                case 0xB070:
                    await PersistAlarmStatusAsync(db, report, cancellationToken);
                    break;
                case 0x70EE:
                    await PersistTerminalEventsAsync(db, report, cancellationToken);
                    break;
                default:
                    throw new InvalidDataException($"Unsupported durable report object 0x{report.ObjectId:X4}.");
            }
        }
        await db.SaveChangesAsync(cancellationToken);
        await transaction.CommitAsync(cancellationToken);
        PersistenceLatency.Record(System.Diagnostics.Stopwatch.GetElapsedTime(started).TotalMilliseconds);
    }

    private static async Task PersistIdentificationAsync(
        WaterMeterDbContext db,
        DurableTelemetryReport report,
        CancellationToken cancellationToken)
    {
        var identifier = MeterIdentificationPayloadParser.ParseB064(report.Payload);
        if (await db.AlarmStatusLogs.AnyAsync(x => x.ReportId == report.ReportId, cancellationToken)) return;

        db.AlarmStatusLogs.Add(new AlarmStatusLog
        {
            DeviceId = report.DeviceId,
            ReportId = report.ReportId,
            Timestamp = report.ReceivedAt,
            LogType = "IdentificationReport",
            Code = "B064",
            IsActive = false,
            Description = identifier
        });
    }

    private static async Task PersistDailyFrozenAsync(
        WaterMeterDbContext db,
        DurableTelemetryReport report,
        CancellationToken cancellationToken)
    {
        var frozen = DailyFrozenPayloadParser.ParseB05C(report.Payload);
        var positive = frozen.PositiveCumulativeRaw * 10.0 / 1000.0;
        var reverse = frozen.ReverseCumulativeRaw * 10.0 / 1000.0;

        if (!await db.DailyFrozenLogs.AnyAsync(x => x.ReportId == report.ReportId, cancellationToken))
        {
            db.DailyFrozenLogs.Add(new DailyFrozenLog
            {
                DeviceId = report.DeviceId,
                ReportId = report.ReportId,
                FrozenAt = report.ReceivedAt,
                ReceivedAt = report.ReceivedAt,
                PositiveCumulative = positive,
                ReverseCumulative = reverse
            });
        }

        var snapshot = await db.DeviceDailyFrozenSnapshots.FindAsync([report.DeviceId], cancellationToken);
        if (snapshot == null)
        {
            snapshot = new DeviceDailyFrozenSnapshot { DeviceId = report.DeviceId };
            db.DeviceDailyFrozenSnapshots.Add(snapshot);
        }
        if (snapshot.FrozenAt <= report.ReceivedAt)
        {
            snapshot.FrozenAt = report.ReceivedAt;
            snapshot.PositiveCumulative = positive;
            snapshot.ReverseCumulative = reverse;
        }
    }

    private static async Task PersistAlarmStatusAsync(
        WaterMeterDbContext db,
        DurableTelemetryReport report,
        CancellationToken cancellationToken)
    {
        var status = AlarmStatusPayloadParser.ParseB070(report.Payload);
        if (!await db.AlarmStatusLogs.AnyAsync(x => x.ReportId == report.ReportId, cancellationToken))
        {
            db.AlarmStatusLogs.Add(new AlarmStatusLog
            {
                DeviceId = report.DeviceId,
                ReportId = report.ReportId,
                Timestamp = report.ReceivedAt,
                LogType = "StatusReport",
                Code = "B070",
                IsActive = true,
                Description = Convert.ToHexString(report.Payload)
            });
        }

        var snapshot = await db.DeviceAlarmSnapshots.FindAsync([report.DeviceId], cancellationToken);
        if (snapshot == null)
        {
            snapshot = new DeviceAlarmSnapshot { DeviceId = report.DeviceId };
            db.DeviceAlarmSnapshots.Add(snapshot);
        }

        if (snapshot.UpdatedAt > report.ReceivedAt) return;
        var previousAlarms = new (int Id, string Code, bool WasActive, bool IsActive)[]
        {
            (1, nameof(snapshot.MeterRemoved), snapshot.MeterRemoved, status.MeterRemoved),
            (2, nameof(snapshot.LowBattery), snapshot.LowBattery, status.LowBattery),
            (3, nameof(snapshot.PumpOff), snapshot.PumpOff, status.PumpOff),
            (4, nameof(snapshot.MagneticInterference), snapshot.MagneticInterference, status.MagneticInterference),
            (5, nameof(snapshot.RelayFault), snapshot.RelayFault, status.RelayFault),
            (6, nameof(snapshot.EmptyPipe), snapshot.EmptyPipe, status.EmptyPipe),
            (7, nameof(snapshot.ExcitationAlarm), snapshot.ExcitationAlarm, status.ExcitationAlarm),
            (8, nameof(snapshot.LowSignal), snapshot.LowSignal, status.LowSignal),
            (9, nameof(snapshot.MeasurementError), snapshot.MeasurementError, status.MeasurementError),
            (10, nameof(snapshot.Backflow), snapshot.Backflow, status.Backflow),
            (11, nameof(snapshot.AbnormallyHighFlow), snapshot.AbnormallyHighFlow, status.AbnormallyHighFlow),
            (12, nameof(snapshot.StorageError), snapshot.StorageError, status.StorageError),
            (13, nameof(snapshot.TrafficCollectionError), snapshot.TrafficCollectionError, status.TrafficCollectionError),
            (14, nameof(snapshot.PowerLockout), snapshot.PowerLockout, status.PowerLockout)
        };
        snapshot.PumpOff = status.PumpOff;
        snapshot.MeterRemoved = status.MeterRemoved;
        snapshot.MagneticInterference = status.MagneticInterference;
        snapshot.RelayFault = status.RelayFault;
        snapshot.EmptyPipe = status.EmptyPipe;
        snapshot.ExcitationAlarm = status.ExcitationAlarm;
        snapshot.LowSignal = status.LowSignal;
        snapshot.MeasurementError = status.MeasurementError;
        snapshot.Backflow = status.Backflow;
        snapshot.AbnormallyHighFlow = status.AbnormallyHighFlow;
        snapshot.StorageError = status.StorageError;
        snapshot.TrafficCollectionError = status.TrafficCollectionError;
        snapshot.LowBattery = status.LowBattery;
        snapshot.PowerLockout = status.PowerLockout;
        snapshot.ExternalPowerConnected = status.ExternalPowerConnected;
        snapshot.UpdatedAt = report.ReceivedAt;

        foreach (var alarm in previousAlarms)
        {
            if (alarm.WasActive != alarm.IsActive)
                await AddAlarmTransitionAsync(db, report, alarm.Id, alarm.Code, alarm.IsActive, cancellationToken);
        }
    }

    private static async Task AddAlarmTransitionAsync(
        WaterMeterDbContext db,
        DurableTelemetryReport report,
        int discriminator,
        string code,
        bool isActive,
        CancellationToken cancellationToken)
    {
        var reportId = ReportIdentity.CreateChild(report.ReportId, discriminator);
        if (await db.AlarmStatusLogs.AnyAsync(x => x.ReportId == reportId, cancellationToken)) return;
        db.AlarmStatusLogs.Add(new AlarmStatusLog
        {
            DeviceId = report.DeviceId,
            ReportId = reportId,
            Timestamp = report.ReceivedAt,
            LogType = "Alarm",
            Code = code,
            IsActive = isActive
        });
    }

    private static async Task PersistTerminalEventsAsync(
        WaterMeterDbContext db,
        DurableTelemetryReport report,
        CancellationToken cancellationToken)
    {
        var events = TerminalEventParser.Parse70EE(report.Payload);
        for (var eventIndex = 0; eventIndex < events.Count; eventIndex++)
        {
            var terminalEvent = events[eventIndex];
            if (terminalEvent.EventCode == 0) continue;
            var reportId = ReportIdentity.CreateChild(report.ReportId, eventIndex);
            if (await db.AlarmStatusLogs.AnyAsync(x => x.ReportId == reportId, cancellationToken)) continue;
            db.AlarmStatusLogs.Add(new AlarmStatusLog
            {
                DeviceId = report.DeviceId,
                ReportId = reportId,
                Timestamp = Instant.FromDateTimeUtc(terminalEvent.TimestampUtc),
                LogType = "Event",
                Code = $"0x{terminalEvent.EventCode:X4}",
                IsActive = true,
                Description = $"SubCode: 0x{terminalEvent.SubEventCode:X2}"
            });
        }
    }
}
