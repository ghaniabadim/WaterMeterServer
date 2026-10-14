using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using WaterMeterServer.Domain.Interfaces;
using WaterMeterServer.Infrastructure.Persistence;
using WaterMeterServer.Infrastructure.Logging;
using WaterMeterServer.Application.Services;

namespace WaterMeterServer.Application.BackgroundWorkers
{
    public class TelemetryBatchProcessor : BackgroundService
    {
        private readonly ITelemetryBuffer _telemetryBuffer;
        private readonly IServiceScopeFactory _scopeFactory;
        private readonly ILogger<TelemetryBatchProcessor> _logger;
        private readonly SystemEventLogger _systemEventLogger;
        private readonly WaterUsageAggregationService _usageAggregationService;

        public TelemetryBatchProcessor(
            ITelemetryBuffer telemetryBuffer,
            IServiceScopeFactory scopeFactory,
            ILogger<TelemetryBatchProcessor> logger,
            SystemEventLogger systemEventLogger,
            WaterUsageAggregationService usageAggregationService)
        {
            _telemetryBuffer = telemetryBuffer;
            _scopeFactory = scopeFactory;
            _logger = logger;
            _systemEventLogger = systemEventLogger;
            _usageAggregationService = usageAggregationService;
        }

        protected override async Task ExecuteAsync(CancellationToken stoppingToken)
        {
            try
            {
                while (!stoppingToken.IsCancellationRequested)
                {
                    var records = await _telemetryBuffer.PopRecordsAsync(100, stoppingToken);
                    if (records.Length == 0)
                        continue;

                    var attempt = 0;
                    while (!stoppingToken.IsCancellationRequested)
                    {
                        try
                        {
                            using var scope = _scopeFactory.CreateScope();
                            var db = scope.ServiceProvider.GetRequiredService<WaterMeterDbContext>();
                            await PersistBatchAsync(db, records, stoppingToken);
                            await _telemetryBuffer.AcknowledgeAsync(records, stoppingToken);
                            _logger.LogInformation("Persisted telemetry batch of {Count} records.", records.Length);
                            break;
                        }
                        catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
                        {
                            throw;
                        }
                        catch (Exception ex)
                        {
                            attempt = Math.Min(attempt + 1, 15);
                            _logger.LogError(ex,
                                "Telemetry batch of {Count} retained for retry; database persistence failed.", records.Length);
                            await Task.Delay(TimeSpan.FromSeconds(attempt * 2), stoppingToken);
                        }
                    }
                }
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
            {
                // Durable recovery across shutdown requires a persistent input queue.
            }
        }

        public async Task PersistBatchAsync(
            WaterMeterDbContext db,
            WaterMeterServer.Domain.Entities.TelemetryRecord[] records,
            CancellationToken cancellationToken)
        {
            await using var transaction = await db.Database.BeginTransactionAsync(cancellationToken);
            var pending = new List<WaterMeterServer.Domain.Entities.TelemetryRecord>();
            foreach (var record in records.DistinctBy(record => (record.DeviceId, record.RecordedAt)))
            {
                if (!await Microsoft.EntityFrameworkCore.EntityFrameworkQueryableExtensions.AnyAsync(
                        db.TelemetryRecords,
                        existing => existing.DeviceId == record.DeviceId && existing.RecordedAt == record.RecordedAt,
                        cancellationToken))
                    pending.Add(record);
            }

            if (pending.Count > 0)
            {
                await db.TelemetryRecords.AddRangeAsync(pending, cancellationToken);
                await _usageAggregationService.AggregateAsync(db, pending.ToArray(), cancellationToken);
                await db.SaveChangesAsync(cancellationToken);
            }
            await transaction.CommitAsync(cancellationToken);
        }
    }
}
