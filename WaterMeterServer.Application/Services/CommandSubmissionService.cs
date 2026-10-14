using Microsoft.EntityFrameworkCore;
using NodaTime;
using WaterMeterServer.Domain.Entities;
using WaterMeterServer.Infrastructure.Persistence;

namespace WaterMeterServer.Application.Services;

public sealed class CommandSubmissionService(WaterMeterDbContext db)
{
    public async Task<CommandSubmissionResult> SubmitAsync(
        string serialNumber,
        byte functionCode,
        IReadOnlyCollection<CommandSubmissionItem> commands,
        CancellationToken cancellationToken)
    {
        if (commands.Count is < 1 or > 5)
            throw new ArgumentException("تعداد فرمان‌ها باید بین ۱ تا ۵ باشد.", nameof(commands));
        if (functionCode is not (0x04 or 0x05 or 0x07 or 0x08))
            throw new ArgumentException("FunctionCode فقط 4، 5، 7 یا 8 است.", nameof(functionCode));
        if (functionCode is 0x07 or 0x08 && commands.Count != 1)
            throw new ArgumentException("برای فرمان‌های رکوردی در هر درخواست فقط یک فرمان مجاز است.", nameof(commands));

        foreach (var command in commands)
        {
            if (command.CommandId is < 0 or > ushort.MaxValue)
                throw new ArgumentException($"شناسهٔ فرمان نامعتبر است: {command.CommandId}.", nameof(commands));
            if (command.Payload is null)
                throw new ArgumentException("Payload فرمان نمی‌تواند null باشد.", nameof(commands));
            if (functionCode == 0x05 && command.Payload.Length == 0)
                throw new ArgumentException("برای FunctionCode=5 ارسال payload الزامی است.", nameof(commands));
            if (functionCode == 0x07 && command.Payload.Length != 7)
                throw new ArgumentException("برای FunctionCode=7، payload باید ۷ بایت باشد.", nameof(commands));
            if (functionCode == 0x08 && command.Payload.Length != 1)
                throw new ArgumentException("برای FunctionCode=8، payload باید یک بایت باشد.", nameof(commands));
        }

        await using var transaction = await db.Database.BeginTransactionAsync(cancellationToken);
        var device = await db.Devices.SingleOrDefaultAsync(x => x.SerialNumber == serialNumber, cancellationToken);
        if (device is null)
            return CommandSubmissionResult.NotFound;

        var createdAt = SystemClock.Instance.GetCurrentInstant();
        var logs = commands.Select(command => new DeviceCommandLog
        {
            DeviceId = device.Id,
            FunctionCode = functionCode,
            CommandId = command.CommandId,
            RequestPayload = command.Payload.ToArray(),
            Status = DeviceCommandStatus.Pending,
            CreatedAt = createdAt,
            SentAt = Instant.MaxValue
        }).ToArray();

        db.DeviceCommandLogs.AddRange(logs);
        device.HasPendingCommands = true;
        await db.SaveChangesAsync(cancellationToken);
        await transaction.CommitAsync(cancellationToken);

        return new CommandSubmissionResult(device.Id, device.SerialNumber, logs.Select(x => x.Id).ToArray());
    }
}

public sealed record CommandSubmissionItem(int CommandId, byte[] Payload);

public sealed record CommandSubmissionResult(long? DeviceId, string? SerialNumber, IReadOnlyList<long> RequestIds)
{
    public bool Found => DeviceId.HasValue;
    public static CommandSubmissionResult NotFound { get; } = new(null, null, Array.Empty<long>());
}
