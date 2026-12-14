using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Microsoft.EntityFrameworkCore;
using NodaTime;
using NodaTime.Text;
using WaterMeterServer.Domain.Entities;
using WaterMeterServer.Infrastructure.Persistence;

namespace WaterMeterServer.WebApi;

public static class OperationHistoryEndpoints
{
    public static IEndpointRouteBuilder MapOperationHistoryEndpoints(this IEndpointRouteBuilder endpoints)
    {
        foreach (var api in new[] { endpoints.MapGroup("/api"), endpoints.MapGroup("/api/v1"), endpoints.MapGroup("/api/v2") })
        {
            api.MapGet("/meters/{serialNumber}/operations", async (HttpContext http,
                string serialNumber, WaterMeterDbContext db, int? limit, int? offset,
                string? status, string? from, string? to, CancellationToken ct) =>
            {
                var scope = ApiAccessContext.Get(http);
                var deviceId = await ApiAccessContext.WithinScope(db.Devices.AsNoTracking(), scope)
                    .Where(item => item.SerialNumber == serialNumber)
                    .Select(item => (long?)item.Id)
                    .SingleOrDefaultAsync(ct);
                if (deviceId is null)
                    return Results.NotFound(new { message = "کنتور با این سریال پیدا نشد." });

                var take = limit ?? 100;
                var skip = offset ?? 0;
                if (take is < 1 or > 200 || skip < 0)
                    return Results.BadRequest(new { message = "limit باید ۱ تا ۲۰۰ و offset غیرمنفی باشد." });
                if (!TryParseRange(from, to, out var start, out var end, out var error))
                    return Results.BadRequest(new { message = error });

                DeviceCommandStatus? parsedStatus = null;
                if (!string.IsNullOrWhiteSpace(status))
                {
                    if (!Enum.TryParse(status, true, out DeviceCommandStatus value) || !Enum.IsDefined(value))
                        return Results.BadRequest(new { message = "status با وضعیت شناخته‌شدهٔ عملیات مطابقت ندارد." });
                    parsedStatus = value;
                }

                var query = db.DeviceCommandLogs.AsNoTracking().Where(item => item.DeviceId == deviceId);
                if (parsedStatus is DeviceCommandStatus statusValue)
                    query = query.Where(item => item.Status == statusValue);
                if (start is Instant fromInstant)
                    query = query.Where(item => item.CreatedAt >= fromInstant);
                if (end is Instant toInstant)
                    query = query.Where(item => item.CreatedAt < toInstant);
                var total = await query.CountAsync(ct);
                var items = await query.OrderByDescending(item => item.CreatedAt).ThenByDescending(item => item.Id)
                    .Skip(skip).Take(take)
                    .Select(item => new OperationItem(item.Id, item.FunctionCode, item.CommandId,
                        item.Status.ToString(), item.AttemptCount, item.RequestedBy, item.ExecutionResult,
                        Format(item.CreatedAt), item.SentAt == Instant.MaxValue ? null : Format(item.SentAt),
                        item.RespondedAt == null ? null : Format(item.RespondedAt.Value)))
                    .ToListAsync(ct);
                return Results.Ok(new OperationPage(items, total, take, skip));
            });
        }
        return endpoints;
    }

    private static bool TryParseRange(string? from, string? to, out Instant? start, out Instant? end,
        out string? error)
    {
        start = null;
        end = null;
        error = null;
        if (from is not null)
        {
            if (!ApiTimestampParser.TryParseInstant(from, out var parsed))
            { error = "from باید زمان ISO 8601 با منطقهٔ زمانی باشد."; return false; }
            start = parsed;
        }
        if (to is not null)
        {
            if (!ApiTimestampParser.TryParseInstant(to, out var parsed))
            { error = "to باید زمان ISO 8601 با منطقهٔ زمانی باشد."; return false; }
            end = parsed;
        }
        if (start is Instant fromInstant && end is Instant toInstant && fromInstant >= toInstant)
        {
            error = "from باید پیش از to باشد.";
            return false;
        }
        return true;
    }

    private static string Format(Instant value) => InstantPattern.ExtendedIso.Format(value);

    public sealed record OperationPage(IReadOnlyList<OperationItem> Items, int Total, int Limit, int Offset);
    public sealed record OperationItem(long Id, byte FunctionCode, int CommandId, string Status,
        int AttemptCount, string? RequestedBy, string? ResultSummary, string CreatedAt,
        string? SentAt, string? RespondedAt);
}
