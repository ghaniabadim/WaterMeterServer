using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Routing;
using Microsoft.AspNetCore.Http;
using Microsoft.EntityFrameworkCore;
using NodaTime;
using WaterMeterServer.Domain.Constants;
using WaterMeterServer.Domain.Entities;
using WaterMeterServer.Infrastructure.Persistence;
using System.Text.Json;

namespace WorkerService.Api;

public static class CommandRequestEndpoints
{
    public static IEndpointRouteBuilder MapCommandRequestEndpoints(this IEndpointRouteBuilder endpoints)
    {
        foreach (var api in new[] { endpoints.MapGroup("/api"), endpoints.MapGroup("/api/v1"), endpoints.MapGroup("/api/v2") })
        {

        api.MapGet("/meters/{serialNumber}/requests", async (
            HttpContext http, string serialNumber, WaterMeterDbContext db, CancellationToken ct) =>
        {
            var accessScope = ApiAccessContext.Get(http);
            var device = await ApiAccessContext.WithinScope(db.Devices.AsNoTracking(), accessScope)
                .SingleOrDefaultAsync(x => x.SerialNumber == serialNumber, ct);
            if (device is null)
                return Results.NotFound(new { message = "کنتور با این سریال پیدا نشد." });

            var commands = await db.DeviceCommandLogs.AsNoTracking()
                .Include(x => x.Attempts)
                .Where(x => x.DeviceId == device.Id)
                .OrderByDescending(x => x.Id)
                .Take(100)
                .ToListAsync(ct);
            var requests = commands.Select(x => new CommandRequestSummary(
                    x.Id, x.FunctionCode, x.CommandId, x.Status.ToString(), x.AttemptCount,
                    x.ExecutionResult, x.CreatedAt,
                    x.SentAt == Instant.MaxValue ? null : x.SentAt,
                    x.RespondedAt,
                    GetNextActionAt(x)))
                .ToList();
            return Results.Ok(requests);
        });

        api.MapGet("/meters/{serialNumber}/settings", async (
            HttpContext http, string serialNumber, WaterMeterDbContext db, CancellationToken ct) =>
        {
            var accessScope = ApiAccessContext.Get(http);
            var device = await ApiAccessContext.WithinScope(db.Devices.AsNoTracking(), accessScope)
                .SingleOrDefaultAsync(x => x.SerialNumber == serialNumber, ct);
            if (device is null)
                return Results.NotFound(new { message = "کنتور با این سریال پیدا نشد." });

            // This endpoint reads a dedicated upserted snapshot, never command history
            // or raw protocol payloads. The security-key object is excluded by decoder.
            var snapshots = await db.DeviceSettingSnapshots.AsNoTracking()
                .Where(x => x.DeviceId == device.Id)
                .OrderBy(x => x.CommandId)
                .Select(x => new { x.CommandId, x.ValueType, x.ValueJson, x.ObservedAt })
                .ToListAsync(ct);

            return Results.Ok(snapshots.Select(snapshot =>
            {
                var definition = WaterMeterServer.Application.Services.CommandObjectCatalog.Find(null, snapshot.CommandId);
                return new
                {
                    objectId = $"0x{snapshot.CommandId:X4}",
                    name = definition?.Name ?? $"Object0x{snapshot.CommandId:X4}",
                    title = definition?.Title ?? $"Object 0x{snapshot.CommandId:X4}",
                    value = JsonSerializer.Deserialize<JsonElement>(snapshot.ValueJson),
                    snapshot.ValueType,
                    snapshot.ObservedAt
                };
            }).ToArray());
        });

        api.MapGet("/requests/{id:long}", async (
            HttpContext http, long id, WaterMeterDbContext db, CancellationToken ct) =>
        {
            var accessScope = ApiAccessContext.Get(http);
            var command = await ApiAccessContext.WithinScope(db.DeviceCommandLogs.AsNoTracking(), accessScope)
                .Include(x => x.Device)
                .Include(x => x.Attempts)
                .Where(x => x.Id == id)
                .SingleOrDefaultAsync(ct);
            return command is null
                ? Results.NotFound(new { message = "درخواست پیدا نشد." })
                : Results.Ok(new
                {
                    command.Id,
                    command.Device.SerialNumber,
                    command.FunctionCode,
                    command.CommandId,
                    Status = command.Status.ToString(),
                    command.AttemptCount,
                    command.ExecutionResult,
                    command.RequestPayload,
                    command.ResponsePayload,
                    Attempts = command.Attempts.OrderBy(attempt => attempt.AttemptNumber).Select(attempt => new
                    {
                        attempt.AttemptNumber,
                        attempt.SessionId,
                        attempt.SequenceNumber,
                        attempt.PreparedAt,
                        attempt.SentAt,
                        attempt.Outcome,
                        attempt.Error
                    }).ToList(),
                    command.CreatedAt,
                    SentAt = command.SentAt == Instant.MaxValue ? (Instant?)null : command.SentAt,
                    command.RespondedAt,
                    NextActionAt = GetNextActionAt(command)
                });
        });

        api.MapPut("/requests/{id:long}/cancellation", async (
            HttpContext http, long id, WaterMeterDbContext db, CancellationToken ct) =>
        {
            var accessScope = ApiAccessContext.Get(http);
            if (!accessScope.HasPermission("commands.write"))
                return Results.StatusCode(StatusCodes.Status403Forbidden);

            await using var transaction = await db.Database.BeginTransactionAsync(ct);
            var command = await ApiAccessContext.WithinScope(
                    db.DeviceCommandLogs.Include(item => item.Device).Include(item => item.Attempts), accessScope)
                .SingleOrDefaultAsync(item => item.Id == id, ct);
            if (command is null)
                return Results.NotFound(new { message = "درخواست پیدا نشد." });

            if (command.Status == DeviceCommandStatus.Cancelled)
                return Results.Ok(new CommandCancellationResult(command.Id, "Cancelled", true));

            if (command.Status != DeviceCommandStatus.Pending)
                return Results.Conflict(new
                {
                    code = "command_not_pending",
                    message = "فقط درخواست در صف قابل لغو است؛ وضعیت این درخواست نهایی شده است."
                });

            if (command.AttemptCount != 0 || command.SentAt != Instant.MaxValue || command.Attempts.Count != 0)
                return Results.Conflict(new
                {
                    code = "command_already_dispatched",
                    message = "ارسال یا آماده‌سازی این درخواست آغاز شده و دیگر قابل لغو نیست."
                });

            command.Status = DeviceCommandStatus.Cancelled;
            command.ExecutionResult = "Cancelled before dispatch.";
            try
            {
                await db.SaveChangesAsync(ct);
                command.Device.HasPendingCommands = await db.DeviceCommandLogs.AnyAsync(
                    item => item.DeviceId == command.DeviceId && item.Status == DeviceCommandStatus.Pending, ct);
                await ApiAccessContext.AuditSensitiveOperationAsync(db, http, "command.cancel",
                    command.Device.SerialNumber,
                    new { requestId = command.Id, status = command.Status.ToString() }, ct);
                await transaction.CommitAsync(ct);
                return Results.Ok(new CommandCancellationResult(command.Id, "Cancelled", false));
            }
            catch (DbUpdateConcurrencyException)
            {
                await transaction.RollbackAsync(ct);
                return Results.Conflict(new
                {
                    code = "command_state_changed",
                    message = "وضعیت درخواست هم‌زمان تغییر کرده است؛ جزئیات را دوباره دریافت کنید."
                });
            }
        });

        api.MapPost("/meters/{serialNumber}/requests", async (
            HttpRequest http, string serialNumber, CreateCommandRequest request,
            WaterMeterDbContext db, WaterMeterServer.Application.Services.CommandSubmissionService submissions,
            CancellationToken ct) =>
        {
            var accessScope = ApiAccessContext.Get(http.HttpContext);
            var idempotencyKey = http.Headers["Idempotency-Key"].ToString();
            if (string.IsNullOrWhiteSpace(idempotencyKey))
                return Results.BadRequest(new { message = "هدر Idempotency-Key الزامی است." });

            if (request.Commands is null || request.Commands.Count == 0 || request.Commands.Count > 5)
                return Results.BadRequest(new { message = "تعداد درخواست‌ها باید بین ۱ تا ۵ باشد." });

            if (request.FunctionCode is not (
                ProtocolConstants.FunCodeReadData or
                ProtocolConstants.FunCodeWriteData or 0x07 or 0x08))
                return Results.BadRequest(new { message = "FunctionCode فقط 4، 5، 7 یا 8 است." });
            var requiredPermission = request.FunctionCode == ProtocolConstants.FunCodeWriteData
                ? "commands.write"
                : "commands.read";
            if (!accessScope.HasPermission(requiredPermission))
                return Results.StatusCode(StatusCodes.Status403Forbidden);
            if (request.FunctionCode is 0x07 or 0x08 && request.Commands.Count != 1)
                return Results.BadRequest(new { message = "برای خواندن رکورد (FunctionCode 7/8) در هر درخواست فقط یک فرمان مجاز است." });

            var commands = new List<WaterMeterServer.Application.Services.CommandSubmissionItem>();
            foreach (var item in request.Commands)
            {
                if (item.CommandId is < 0 or > ushort.MaxValue)
                    return Results.BadRequest(new { message = $"CommandId نامعتبر است: {item.CommandId}." });

                byte[] payload;
                try
                {
                    payload = string.IsNullOrWhiteSpace(item.PayloadBase64)
                        ? Array.Empty<byte>()
                        : Convert.FromBase64String(item.PayloadBase64);
                }
                catch (FormatException)
                {
                    return Results.BadRequest(new { message = "PayloadBase64 معتبر نیست." });
                }

                if (request.FunctionCode == ProtocolConstants.FunCodeWriteData && payload.Length == 0)
                    return Results.BadRequest(new { message = "برای FunctionCode=5 ارسال payload الزامی است." });
                if (request.FunctionCode == 0x07 && payload.Length != 7)
                    return Results.BadRequest(new { message = "برای FunctionCode=7، payload باید ۷ بایت BCD زمان شروع و limit باشد." });
                if (request.FunctionCode == 0x08 && payload.Length != 1)
                    return Results.BadRequest(new { message = "برای FunctionCode=8، payload باید یک بایت تعداد رکورد باشد." });

                commands.Add(new WaterMeterServer.Application.Services.CommandSubmissionItem(item.CommandId, payload));
            }

            WaterMeterServer.Application.Services.CommandSubmissionResult result;
            try
            {
                result = await submissions.SubmitAsync(serialNumber, request.FunctionCode, commands, ct,
                    idempotencyKey, accessScope);
            }
            catch (ArgumentException ex)
            {
                return Results.BadRequest(new { message = ex.Message });
            }
            if (!result.Found)
                return Results.NotFound(new { message = "کنتور با این سریال پیدا نشد." });
            if (result.IdempotencyConflict)
                return Results.Conflict(new { message = "Idempotency-Key قبلاً برای محتوای دیگری استفاده شده است." });

            await ApiAccessContext.AuditSensitiveOperationAsync(db, http.HttpContext, "command.batch_submit", serialNumber,
                new { requestIds = result.RequestIds, functionCode = request.FunctionCode, commandCount = commands.Count, replayed = result.Replayed }, ct);

            return Results.Accepted(
                result.RequestIds.Count == 1
                    ? ApiResourceLocation.For(http.HttpContext, $"requests/{result.RequestIds[0]}")
                    : ApiResourceLocation.For(http.HttpContext,
                        $"meters/{Uri.EscapeDataString(serialNumber)}/requests"),
                new { meter = result.SerialNumber, status = "Pending",
                    requestId = result.RequestIds.Count == 1 ? result.RequestIds[0] : (long?)null,
                    requestIds = result.RequestIds, replayed = result.Replayed });
        });

        }

        return endpoints;
    }

    private static Instant? GetNextActionAt(DeviceCommandLog command)
    {
        if (command.Status != DeviceCommandStatus.Pending)
            return null;

        var retryInterval = NodaTime.Duration.FromTimeSpan(
            WaterMeterServer.Domain.Models.CommandRetryPolicy.RetryInterval);
        if (command.AttemptCount == 0)
            return command.CreatedAt + NodaTime.Duration.FromTimeSpan(
                WaterMeterServer.Domain.Models.CommandRetryPolicy.QueueLifetime);

        var latestAttempt = command.Attempts
            .OrderByDescending(attempt => attempt.AttemptNumber)
            .FirstOrDefault();
        return latestAttempt?.Outcome switch
        {
            "Sent" when latestAttempt.SentAt.HasValue => latestAttempt.SentAt.Value + retryInterval,
            "WriteFailedUnknown" => latestAttempt.PreparedAt + retryInterval,
            "Prepared" => null,
            _ when command.SentAt != Instant.MaxValue => command.SentAt + retryInterval,
            _ => null
        };
    }

    public sealed record CreateCommandRequest(byte FunctionCode, List<CommandItem> Commands);
    public sealed record CommandItem(int CommandId, string? PayloadBase64);
    public sealed record CommandRequestSummary(long Id, byte FunctionCode, int CommandId, string Status,
        int AttemptCount, string? ExecutionResult, Instant CreatedAt, Instant? SentAt, Instant? RespondedAt, Instant? NextActionAt);
    public sealed record CommandCancellationResult(long Id, string Status, bool AlreadyCancelled);
}
