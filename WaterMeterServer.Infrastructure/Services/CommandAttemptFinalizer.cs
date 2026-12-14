using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using NodaTime;
using WaterMeterServer.Domain.Constants;
using WaterMeterServer.Domain.Interfaces;
using WaterMeterServer.Infrastructure.Persistence;

namespace WaterMeterServer.Infrastructure.Services;

public sealed class CommandAttemptFinalizer(IServiceScopeFactory scopeFactory) : ICommandAttemptFinalizer
{
    public async Task<int?> FinalizeAsync(IReadOnlyCollection<long> attemptIds, bool sent, string? error)
    {
        if (attemptIds.Count == 0)
            return null;

        using var scope = scopeFactory.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<WaterMeterDbContext>();
        var attempts = await db.DeviceCommandAttempts
            .Include(x => x.DeviceCommandLog)
            .Where(x => attemptIds.Contains(x.Id) && x.Outcome == "Prepared")
            .ToListAsync();

        var now = SystemClock.Instance.GetCurrentInstant();
        foreach (var attempt in attempts)
        {
            attempt.Outcome = sent ? "Sent" : "WriteFailedUnknown";
            attempt.SentAt = sent ? now : null;
            attempt.Error = sent ? null : error;
            if (sent)
                attempt.DeviceCommandLog.SentAt = now;
        }

        var latestReadAttempt = sent
            ? attempts
                .Where(attempt => attempt.DeviceCommandLog.FunctionCode is
                    ProtocolConstants.FunCodeReadData or
                    ProtocolConstants.FunCodeReadRecordsByTime or
                    ProtocolConstants.FunCodeReadRecentRecords)
                .Select(attempt => (int?)attempt.AttemptNumber)
                .Max()
            : null;

        await db.SaveChangesAsync();
        return latestReadAttempt;
    }
}
