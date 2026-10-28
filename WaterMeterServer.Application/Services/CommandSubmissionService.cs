using System.Security.Cryptography;
using System.Text;
using Microsoft.EntityFrameworkCore;
using NodaTime;
using WaterMeterServer.Domain.Constants;
using WaterMeterServer.Domain.Entities;
using WaterMeterServer.Domain.Models;
using WaterMeterServer.Infrastructure.Persistence;

namespace WaterMeterServer.Application.Services;

public sealed class CommandSubmissionService(WaterMeterDbContext db)
{
    public async Task<CommandSubmissionResult> SubmitAsync(
        string serialNumber,
        byte functionCode,
        IReadOnlyCollection<CommandSubmissionItem> commands,
        CancellationToken cancellationToken,
        string? idempotencyKey = null,
        ApiAccessScope? accessScope = null)
    {
        if (commands.Count is < 1 or > 5)
            throw new ArgumentException("تعداد فرمان‌ها باید بین ۱ تا ۵ باشد.", nameof(commands));
        if (functionCode is not (0x04 or 0x05 or 0x07 or 0x08))
            throw new ArgumentException("FunctionCode فقط 4، 5، 7 یا 8 است.", nameof(functionCode));
        if (functionCode is 0x07 or 0x08 && commands.Count != 1)
            throw new ArgumentException("برای فرمان‌های رکوردی در هر درخواست فقط یک فرمان مجاز است.", nameof(commands));

        var commandItems = commands.ToArray();
        foreach (var command in commandItems)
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
            if (!CommandObjectCatalog.Validate(functionCode, command.CommandId, command.Payload, out var catalogError))
                throw new ArgumentException(catalogError, nameof(commands));
        }

        var commandKeys = CreateCommandKeys(idempotencyKey, commandItems.Length);
        try
        {
            return await SubmitInTransactionAsync(serialNumber, functionCode, commandItems,
                commandKeys, accessScope, cancellationToken);
        }
        catch (DbUpdateException) when (commandKeys is not null)
        {
            // The unique index arbitrates concurrent submissions with the same key.
            // After the losing transaction rolls back, resolve the winner and compare its content.
            db.ChangeTracker.Clear();
            var device = await ApplyScope(db.Devices.AsNoTracking(), accessScope)
                .SingleOrDefaultAsync(x => x.SerialNumber == serialNumber, cancellationToken);
            if (device is null) return CommandSubmissionResult.NotFound;
            var existing = await FindExistingAsync(device.Id, commandKeys, cancellationToken);
            if (existing.Count == 0) throw;
            return ResolveExisting(device.Id, device.SerialNumber, functionCode, commandItems, commandKeys, existing);
        }
    }

    private async Task<CommandSubmissionResult> SubmitInTransactionAsync(
        string serialNumber,
        byte functionCode,
        CommandSubmissionItem[] commands,
        string[]? commandKeys,
        ApiAccessScope? accessScope,
        CancellationToken cancellationToken)
    {
        await using var transaction = await db.Database.BeginTransactionAsync(cancellationToken);
        var device = await ApplyScope(db.Devices, accessScope)
            .Include(x => x.DeviceModel)
            .ThenInclude(x => x.Capabilities)
            .SingleOrDefaultAsync(x => x.SerialNumber == serialNumber, cancellationToken);
        if (device is null)
            return CommandSubmissionResult.NotFound;

        var requiredMode = functionCode switch
        {
            0x04 => "read",
            0x05 => "write",
            0x07 or 0x08 => "record",
            _ => throw new ArgumentOutOfRangeException(nameof(functionCode))
        };
        foreach (var command in commands)
        {
            var requiredCapability = DeviceModelCapabilityCodes.ForCommand(requiredMode, command.CommandId);
            if (!device.DeviceModel.Capabilities.Any(capability => capability.Code == requiredCapability))
                throw new ArgumentException(
                    $"مدل کنتور قابلیت {requiredCapability} را ندارد.", nameof(commands));
        }

        var requestedBy = accessScope?.UserId is long userId
            ? await db.ApiUsers.AsNoTracking().Where(user => user.Id == userId)
                .Select(user => user.Username).SingleOrDefaultAsync(cancellationToken)
            : null;

        if (commandKeys is not null)
        {
            var existing = await FindExistingAsync(device.Id, commandKeys, cancellationToken);
            if (existing.Count > 0)
                return ResolveExisting(device.Id, device.SerialNumber, functionCode, commands, commandKeys, existing);
        }

        var createdAt = SystemClock.Instance.GetCurrentInstant();
        var logs = commands.Select((command, index) => new DeviceCommandLog
        {
            DeviceId = device.Id,
            RequestedBy = requestedBy,
            FunctionCode = functionCode,
            CommandId = command.CommandId,
            RequestPayload = command.Payload.ToArray(),
            IdempotencyKey = commandKeys?[index],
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

    private Task<List<DeviceCommandLog>> FindExistingAsync(
        long deviceId,
        string[] commandKeys,
        CancellationToken cancellationToken) => db.DeviceCommandLogs.AsNoTracking()
        .Where(x => x.DeviceId == deviceId && x.IdempotencyKey != null && commandKeys.Contains(x.IdempotencyKey))
        .OrderBy(x => x.IdempotencyKey)
        .ToListAsync(cancellationToken);

    private static IQueryable<Device> ApplyScope(IQueryable<Device> devices, ApiAccessScope? scope)
    {
        if (scope is null || scope.IsSystemAdministrator)
            return devices;
        if (scope.TenantId is not long tenantId)
            return devices.Where(_ => false);

        return devices.Where(device => device.TenantId == tenantId &&
            device.Tenant != null && device.Tenant.Status == TenantStatus.Active);
    }

    private static CommandSubmissionResult ResolveExisting(
        long deviceId,
        string serialNumber,
        byte functionCode,
        CommandSubmissionItem[] commands,
        string[] commandKeys,
        List<DeviceCommandLog> existing)
    {
        if (existing.Count != commands.Length) return CommandSubmissionResult.Conflict(deviceId, serialNumber);
        var byKey = existing.ToDictionary(x => x.IdempotencyKey!, StringComparer.Ordinal);
        for (var index = 0; index < commands.Length; index++)
        {
            if (!byKey.TryGetValue(commandKeys[index], out var prior) ||
                prior.FunctionCode != functionCode || prior.CommandId != commands[index].CommandId ||
                !(prior.RequestPayload ?? Array.Empty<byte>()).AsSpan().SequenceEqual(commands[index].Payload))
                return CommandSubmissionResult.Conflict(deviceId, serialNumber);
        }

        return new CommandSubmissionResult(deviceId, serialNumber,
            commandKeys.Select(key => byKey[key].Id).ToArray(), Replayed: true);
    }

    private static string[]? CreateCommandKeys(string? idempotencyKey, int commandCount)
    {
        if (idempotencyKey is null) return null;
        var normalized = idempotencyKey.Trim();
        if (normalized.Length is < 1 or > 128)
            throw new ArgumentException("Idempotency-Key باید بین ۱ تا ۱۲۸ نویسه باشد.", nameof(idempotencyKey));

        var keyHash = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(normalized)));
        return Enumerable.Range(0, commandCount).Select(index => $"{keyHash}:{index:D2}").ToArray();
    }
}

public sealed record CommandSubmissionItem(int CommandId, byte[] Payload);

public sealed record CommandSubmissionResult(
    long? DeviceId,
    string? SerialNumber,
    IReadOnlyList<long> RequestIds,
    bool IdempotencyConflict = false,
    bool Replayed = false)
{
    public bool Found => DeviceId.HasValue;
    public static CommandSubmissionResult NotFound { get; } = new(null, null, Array.Empty<long>());
    public static CommandSubmissionResult Conflict(long deviceId, string serialNumber) =>
        new(deviceId, serialNumber, Array.Empty<long>(), IdempotencyConflict: true);
}
