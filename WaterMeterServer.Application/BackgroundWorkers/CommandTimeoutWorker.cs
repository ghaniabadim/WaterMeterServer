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
        private readonly Instant _processStartedAt;

        public CommandTimeoutWorker(
            IServiceScopeFactory scopeFactory,
            SystemEventLogger systemEventLogger,
            ILogger<CommandTimeoutWorker> logger)
        {
            _scopeFactory = scopeFactory;
            _systemEventLogger = systemEventLogger;
            _logger = logger;
            _processStartedAt = SystemClock.Instance.GetCurrentInstant();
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

            // A Prepared attempt older than this process belongs to a previous process
            // that stopped between persisting the intent and recording the TCP result.
            var interruptedAttempts = await db.DeviceCommandAttempts
                .Where(x => x.Outcome == "Prepared" && x.PreparedAt < _processStartedAt)
                .ToListAsync(stoppingToken);
            foreach (var attempt in interruptedAttempts)
            {
                attempt.Outcome = "WriteFailedUnknown";
                attempt.Error = "Process stopped before the TCP write outcome was recorded.";
            }

            var expiring = await db.DeviceCommandLogs
                .Where(x => x.Status == DeviceCommandStatus.Pending &&
                    !x.Attempts.Any(a => a.AttemptNumber == x.AttemptCount && a.Outcome == "Prepared") &&
                    ((x.AttemptCount == 0 && x.SentAt == Instant.MaxValue && x.CreatedAt <= queueCutoff) ||
                     (x.Attempts.Any(a => a.AttemptNumber == x.AttemptCount && a.Outcome == "Sent" && a.SentAt <= attemptCutoff) ||
                      x.Attempts.Any(a => a.AttemptNumber == x.AttemptCount && a.Outcome == "WriteFailedUnknown" && a.PreparedAt <= attemptCutoff) ||
                      (!x.Attempts.Any() && x.AttemptCount > 0 && x.SentAt <= attemptCutoff))))
                .ToListAsync(stoppingToken);
            if (expiring.Count == 0 && interruptedAttempts.Count == 0)
                return;

            var changed = 0;
            foreach (var command in expiring)
            {
                var terminalStatus = CommandRetryPolicy.GetExpiredStatus(
                    command.AttemptCount > 0,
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
            if (changed == 0 && interruptedAttempts.Count == 0)
                return;

            await db.SaveChangesAsync(stoppingToken);
            if (changed == 0)
                return;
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
