using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using NodaTime;
using WaterMeterServer.Domain.Entities;
using WaterMeterServer.Domain.Models;
using WaterMeterServer.Infrastructure.Logging;
using WaterMeterServer.Infrastructure.Persistence;

namespace WaterMeterServer.Application.BackgroundWorkers
{
    public sealed class CommandTimeoutWorker : BackgroundService
    {
        private readonly IServiceScopeFactory _scopeFactory;
        private readonly SystemEventLogger _systemEventLogger;
        private readonly ILogger<CommandTimeoutWorker> _logger;

        public CommandTimeoutWorker(
            IServiceScopeFactory scopeFactory,
            SystemEventLogger systemEventLogger,
            ILogger<CommandTimeoutWorker> logger)
        {
            _scopeFactory = scopeFactory;
            _systemEventLogger = systemEventLogger;
            _logger = logger;
        }

        protected override async Task ExecuteAsync(CancellationToken stoppingToken)
        {
            using var timer = new PeriodicTimer(TimeSpan.FromSeconds(5));
            try
            {
                while (await timer.WaitForNextTickAsync(stoppingToken))
                {
                    try
                    {
                        await FinalizeExpiredCommandsAsync(stoppingToken);
                    }
                    catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
                    {
                        throw;
                    }
                    catch (Exception ex)
                    {
                        _logger.LogError(ex, "Command timeout worker iteration failed; it will retry on the next tick.");
                    }
                }
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
            {
            }
        }

        private async Task FinalizeExpiredCommandsAsync(CancellationToken stoppingToken)
        {
            using var scope = _scopeFactory.CreateScope();
            var db = scope.ServiceProvider.GetRequiredService<WaterMeterDbContext>();
            var now = SystemClock.Instance.GetCurrentInstant();
            var queueCutoff = now - Duration.FromTimeSpan(CommandRetryPolicy.QueueLifetime);
            var attemptCutoff = now - Duration.FromTimeSpan(CommandRetryPolicy.RetryInterval);
            var expiring = await db.DeviceCommandLogs
                .Where(x => x.Status == DeviceCommandStatus.Pending &&
                    ((x.SentAt == Instant.MaxValue && x.CreatedAt <= queueCutoff) ||
                     x.SentAt <= attemptCutoff))
                .ToListAsync(stoppingToken);
            if (expiring.Count == 0)
                return;

            var changed = 0;
            foreach (var command in expiring)
            {
                var terminalStatus = CommandRetryPolicy.GetExpiredStatus(
                    command.SentAt != Instant.MaxValue,
                    command.FunctionCode,
                    command.AttemptCount);
                if (terminalStatus is null)
                    continue;

                command.Status = terminalStatus.Value;
                if (terminalStatus == DeviceCommandStatus.QueueExpired)
                    command.ExecutionResult = "Command expired in queue before it was sent.";
                else
                {
                    command.ExecutionResult = command.FunctionCode ==
                        WaterMeterServer.Domain.Constants.ProtocolConstants.FunCodeWriteData
                        ? "Timeout: write outcome is unknown; automatic retry was skipped to prevent repeating a side effect."
                        : "Timeout: no response after the configured command attempts.";
                }

                changed++;
            }
            if (changed == 0)
                return;

            await db.SaveChangesAsync(stoppingToken);
            var affectedDeviceIds = expiring
                .Where(command => command.Status == DeviceCommandStatus.QueueExpired || command.Status == DeviceCommandStatus.Timeout)
                .Select(command => command.DeviceId)
                .Distinct()
                .ToArray();
            var affectedDevices = await db.Devices
                .Where(device => affectedDeviceIds.Contains(device.Id))
                .ToListAsync(stoppingToken);
            foreach (var device in affectedDevices)
            {
                device.HasPendingCommands = await db.DeviceCommandLogs.AnyAsync(
                    command => command.DeviceId == device.Id && command.Status == DeviceCommandStatus.Pending,
                    stoppingToken);
            }
            await db.SaveChangesAsync(stoppingToken);
            _logger.LogWarning("Finalized {Count} expired or timed out pending commands.", changed);
            await _systemEventLogger.LogEventAsync(
                WaterMeterServer.Domain.Entities.LogLevel.Warning,
                "Command",
                $"{changed} command(s) expired or timed out.");
        }
    }
}
