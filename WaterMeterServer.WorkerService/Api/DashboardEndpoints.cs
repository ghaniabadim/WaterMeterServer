using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Microsoft.EntityFrameworkCore;
using NodaTime;
using NodaTime.Text;
using WaterMeterServer.Infrastructure.Persistence;

namespace WorkerService.Api;

public static class DashboardEndpoints
{
    public static IEndpointRouteBuilder MapDashboardEndpoints(this IEndpointRouteBuilder endpoints)
    {
        foreach (var api in new[] { endpoints.MapGroup("/api"), endpoints.MapGroup("/api/v1") })
        {
            api.MapGet("/dashboard", async (HttpContext http, WaterMeterDbContext db,
                IConfiguration configuration, string? from, string? to, string? granularity,
                int? recentWithinMinutes, long? operatingUnitId,
                CancellationToken ct) =>
            {
                if (!TryParseRange(from, to, out var start, out var end, out var error))
                    return Results.BadRequest(new { message = error });

                var resolution = granularity?.Trim().ToLowerInvariant();
                if (resolution is not ("hourly" or "daily" or "monthly"))
                    return Results.BadRequest(new { message = "granularity باید hourly، daily یا monthly باشد." });
                var configuredRecentMinutes = configuration.GetValue<int?>("Dashboard:RecentlySeenWithinMinutes");
                var recentMinutes = recentWithinMinutes ?? configuredRecentMinutes ?? 0;
                if (recentMinutes is < 1 or > 10080)
                    return Results.BadRequest(new
                    {
                        message = "آستانهٔ اخیراً دیده‌شده باید ۱ تا ۱۰۰۸۰ باشد؛ recentWithinMinutes یا Dashboard:RecentlySeenWithinMinutes را تنظیم کنید."
                    });

                var range = end - start;
                var maxRange = resolution switch
                {
                    "hourly" => Duration.FromDays(31),
                    "daily" => Duration.FromDays(366),
                    _ => Duration.FromDays(3660)
                };
                if (range > maxRange)
                    return Results.BadRequest(new { message = "بازهٔ درخواستی برای این تفکیک بیش از حد مجاز است." });

                var scope = ApiAccessContext.Get(http);
                var meters = ApiAccessContext.WithinScope(db.Devices.AsNoTracking(), scope);
                long? effectiveOperatingUnitId = operatingUnitId ?? scope.ActiveOperatingUnitId;
                if (operatingUnitId is long selectedUnitId)
                {
                    var accessibleUnits = await ApiAccessContext.WithinScope(
                            db.OperatingUnits.AsNoTracking(), scope)
                        .Select(unit => new { unit.Id, unit.ParentId, unit.TenantId })
                        .ToListAsync(ct);
                    var selectedUnit = accessibleUnits.SingleOrDefault(unit => unit.Id == selectedUnitId);
                    if (selectedUnit is null ||
                        !ApiAccessContext.CanAccessOperatingUnit(scope, selectedUnitId))
                        return Results.StatusCode(StatusCodes.Status403Forbidden);

                    var allowedUnitIds = accessibleUnits.Select(unit => unit.Id).ToHashSet();
                    var selectedUnitIds = new HashSet<long> { selectedUnitId };
                    bool expanded;
                    do
                    {
                        expanded = false;
                        foreach (var unit in accessibleUnits)
                            if (unit.ParentId is long parentId && selectedUnitIds.Contains(parentId) &&
                                unit.TenantId == selectedUnit.TenantId &&
                                allowedUnitIds.Contains(unit.Id) && selectedUnitIds.Add(unit.Id))
                                expanded = true;
                    } while (expanded);
                    meters = meters.Where(meter => meter.OperatingUnitId.HasValue &&
                        selectedUnitIds.Contains(meter.OperatingUnitId.Value));
                }
                var meterIds = meters.Select(item => item.Id);
                var now = SystemClock.Instance.GetCurrentInstant();
                var recentCutoff = now - Duration.FromMinutes(recentMinutes);
                var totalMeters = await meters.CountAsync(ct);
                var recentlySeenMeters = await meters.CountAsync(item => item.LastSeenAt != null &&
                    item.LastSeenAt >= recentCutoff, ct);
                var activeAlarmCount = await db.DeviceAlarmSnapshots.AsNoTracking()
                    .Where(item => meterIds.Contains(item.DeviceId))
                    .Select(item =>
                        (item.PumpOff ? 1 : 0) + (item.MeterRemoved ? 1 : 0) +
                        (item.MagneticInterference ? 1 : 0) + (item.RelayFault ? 1 : 0) +
                        (item.EmptyPipe ? 1 : 0) + (item.ExcitationAlarm ? 1 : 0) +
                        (item.LowSignal ? 1 : 0) + (item.MeasurementError ? 1 : 0) +
                        (item.Backflow ? 1 : 0) + (item.AbnormallyHighFlow ? 1 : 0) +
                        (item.StorageError ? 1 : 0) + (item.TrafficCollectionError ? 1 : 0) +
                        (item.LowBattery ? 1 : 0) + (item.PowerLockout ? 1 : 0))
                    .SumAsync(ct);

                IReadOnlyList<ConsumptionPoint> consumption = resolution switch
                {
                    "hourly" => await db.HourlyWaterUsages.AsNoTracking()
                        .Where(item => meterIds.Contains(item.DeviceId) && item.HourStart >= start && item.HourStart < end)
                        .GroupBy(item => item.HourStart)
                        .OrderBy(group => group.Key)
                        .Select(group => new ConsumptionPoint(Format(group.Key), group.Sum(item => item.PositiveUsage),
                            group.Sum(item => item.ReverseUsage), group.Sum(item => item.NetUsage)))
                        .ToListAsync(ct),
                    "daily" => await db.DailyWaterUsages.AsNoTracking()
                        .Where(item => meterIds.Contains(item.DeviceId) && item.FirstReadingAt < end && item.LastReadingAt >= start)
                        .GroupBy(item => item.UsageDate)
                        .OrderBy(group => group.Key)
                        .Select(group => new ConsumptionPoint(group.Key.ToString("yyyy-MM-dd", null),
                            group.Sum(item => item.PositiveUsage), group.Sum(item => item.ReverseUsage),
                            group.Sum(item => item.NetUsage)))
                        .ToListAsync(ct),
                    _ => await db.MonthlyWaterUsages.AsNoTracking()
                        .Where(item => meterIds.Contains(item.DeviceId) && item.FirstReadingAt < end && item.LastReadingAt >= start)
                        .GroupBy(item => new { item.UsageYear, item.UsageMonth })
                        .OrderBy(group => group.Key.UsageYear).ThenBy(group => group.Key.UsageMonth)
                        .Select(group => new ConsumptionPoint(
                            group.Key.UsageYear.ToString("D4") + "-" + group.Key.UsageMonth.ToString("D2"),
                            group.Sum(item => item.PositiveUsage), group.Sum(item => item.ReverseUsage),
                            group.Sum(item => item.NetUsage)))
                        .ToListAsync(ct)
                };

                var recentAlarms = await db.AlarmStatusLogs.AsNoTracking()
                    .Where(item => meterIds.Contains(item.DeviceId) && item.LogType == "Alarm")
                    .OrderByDescending(item => item.Timestamp).ThenByDescending(item => item.Id)
                    .Take(10)
                    .Select(item => new RecentAlarm(item.Device.SerialNumber, Format(item.Timestamp),
                        item.Code, item.IsActive))
                    .ToListAsync(ct);
                var recentOperationsQuery = ApiAccessContext.WithinScope(db.DeviceCommandLogs.AsNoTracking(), scope);
                if (operatingUnitId is not null)
                    recentOperationsQuery = recentOperationsQuery.Where(item => item.Device.OperatingUnitId.HasValue &&
                        meterIds.Contains(item.DeviceId));
                var recentOperations = await recentOperationsQuery
                    .OrderByDescending(item => item.CreatedAt).ThenByDescending(item => item.Id)
                    .Take(10)
                    .Select(item => new RecentOperation(item.Id, item.Device.SerialNumber,
                        item.CommandId, item.FunctionCode, item.Status.ToString(), item.RequestedBy, Format(item.CreatedAt),
                        item.RespondedAt == null ? null : Format(item.RespondedAt.Value)))
                    .ToListAsync(ct);

                return Results.Ok(new DashboardResponse(effectiveOperatingUnitId, totalMeters, recentlySeenMeters, recentMinutes,
                    activeAlarmCount, resolution, Format(start), Format(end), consumption, recentAlarms, recentOperations));
            });
        }
        return endpoints;
    }

    private static bool TryParseRange(string? from, string? to, out Instant start, out Instant end,
        out string? error)
    {
        error = null;
        start = default;
        end = default;
        if (string.IsNullOrWhiteSpace(from) || string.IsNullOrWhiteSpace(to))
        {
            error = "پارامترهای from و to الزامی هستند.";
            return false;
        }
        var parsedStart = InstantPattern.ExtendedIso.Parse(from);
        var parsedEnd = InstantPattern.ExtendedIso.Parse(to);
        if (!parsedStart.Success || !parsedEnd.Success)
        {
            error = "from و to باید زمان ISO 8601 با منطقهٔ زمانی باشند.";
            return false;
        }
        start = parsedStart.Value;
        end = parsedEnd.Value;
        if (start >= end)
        {
            error = "from باید پیش از to باشد.";
            return false;
        }
        return true;
    }

    private static string Format(Instant value) => InstantPattern.ExtendedIso.Format(value);

    public sealed record DashboardResponse(long? OperatingUnitId, int TotalMeters, int RecentlySeenMeters, int RecentWithinMinutes,
        int ActiveAlarmCount, string Granularity, string From, string To,
        IReadOnlyList<ConsumptionPoint> Consumption, IReadOnlyList<RecentAlarm> RecentAlarms,
        IReadOnlyList<RecentOperation> RecentOperations);
    public sealed record ConsumptionPoint(string Period, double PositiveUsage, double ReverseUsage, double NetUsage);
    public sealed record RecentAlarm(string SerialNumber, string Timestamp, string Code, bool IsActive);
    public sealed record RecentOperation(long Id, string SerialNumber, int CommandId, byte FunctionCode,
        string Status, string? RequestedBy, string CreatedAt, string? RespondedAt);
}
