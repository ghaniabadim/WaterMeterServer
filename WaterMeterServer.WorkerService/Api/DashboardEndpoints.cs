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
        foreach (var api in new[] { endpoints.MapGroup("/api"), endpoints.MapGroup("/api/v1"), endpoints.MapGroup("/api/v2") })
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
                var connectionCounts = await meters.GroupBy(_ => 1)
                    .Select(group => new ConnectionCounts(group.Count(),
                        group.Count(item => item.LastSeenAt != null && item.LastSeenAt >= recentCutoff),
                        group.Count(item => item.LastSeenAt != null && item.LastSeenAt < recentCutoff),
                        group.Count(item => item.LastSeenAt == null)))
                    .SingleOrDefaultAsync(ct);
                int totalMeters = connectionCounts?.TotalMeters ?? 0;
                int stableConnectionMeters = connectionCounts?.StableMeters ?? 0;
                int unstableConnectionMeters = connectionCounts?.UnstableMeters ?? 0;
                int unknownConnectionMeters = connectionCounts?.UnknownMeters ?? 0;
                int recentlySeenMeters = stableConnectionMeters;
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

                return Results.Ok(new DashboardResponse(effectiveOperatingUnitId, totalMeters, recentlySeenMeters,
                    stableConnectionMeters, unstableConnectionMeters, unknownConnectionMeters, recentMinutes,
                    activeAlarmCount, resolution, Format(start), Format(end), consumption, recentAlarms, recentOperations));
            });

            api.MapGet("/dashboard/map", async (HttpContext http, WaterMeterDbContext db,
                long? operatingUnitId, double? south, double? west, double? north, double? east,
                bool? hasAlert, int? limit, int? offset, CancellationToken ct) =>
            {
                int take = limit ?? 5000;
                int skip = offset ?? 0;
                bool anyBounds = south.HasValue || west.HasValue || north.HasValue || east.HasValue;
                if (take is < 1 or > 5000 || skip < 0 ||
                    anyBounds && (!south.HasValue || !west.HasValue || !north.HasValue || !east.HasValue ||
                        south < -90 || north > 90 || west < -180 || east > 180 || south >= north || west >= east))
                    return Results.BadRequest(new { message = "محدودهٔ نقشه یا صفحه‌بندی نامعتبر است." });

                var scope = ApiAccessContext.Get(http);
                var query = ApiAccessContext.WithinScope(db.Devices.AsNoTracking(), scope)
                    .Where(device => !device.IsArchived && device.InstallationLatitude.HasValue &&
                        device.InstallationLongitude.HasValue);
                long? effectiveUnitId = operatingUnitId ?? scope.ActiveOperatingUnitId;
                if (effectiveUnitId is long selectedUnitId)
                {
                    var accessibleUnits = await ApiAccessContext.WithinScope(
                            db.OperatingUnits.AsNoTracking(), scope)
                        .Select(unit => new { unit.Id, unit.ParentId, unit.TenantId })
                        .ToListAsync(ct);
                    var selectedUnit = accessibleUnits.SingleOrDefault(unit => unit.Id == selectedUnitId);
                    if (selectedUnit is null || !ApiAccessContext.CanAccessOperatingUnit(scope, selectedUnitId))
                        return Results.StatusCode(StatusCodes.Status403Forbidden);

                    var selectedIds = new HashSet<long> { selectedUnitId };
                    bool expanded;
                    do
                    {
                        expanded = false;
                        foreach (var unit in accessibleUnits)
                            if (unit.ParentId is long parentId && selectedIds.Contains(parentId) &&
                                unit.TenantId == selectedUnit.TenantId && selectedIds.Add(unit.Id))
                                expanded = true;
                    } while (expanded);
                    query = query.Where(device => device.OperatingUnitId.HasValue &&
                        selectedIds.Contains(device.OperatingUnitId.Value));
                }
                if (south is double minLatitude && north is double maxLatitude &&
                    west is double minLongitude && east is double maxLongitude)
                    query = query.Where(device => device.InstallationLatitude >= minLatitude &&
                        device.InstallationLatitude <= maxLatitude && device.InstallationLongitude >= minLongitude &&
                        device.InstallationLongitude <= maxLongitude);

                var hasActiveAlertQuery = db.DeviceAlarmSnapshots.AsNoTracking().Where(alarm =>
                    (alarm.PumpOff ? 1 : 0) + (alarm.MeterRemoved ? 1 : 0) +
                    (alarm.MagneticInterference ? 1 : 0) + (alarm.RelayFault ? 1 : 0) +
                    (alarm.EmptyPipe ? 1 : 0) + (alarm.ExcitationAlarm ? 1 : 0) +
                    (alarm.LowSignal ? 1 : 0) + (alarm.MeasurementError ? 1 : 0) +
                    (alarm.Backflow ? 1 : 0) + (alarm.AbnormallyHighFlow ? 1 : 0) +
                    (alarm.StorageError ? 1 : 0) + (alarm.TrafficCollectionError ? 1 : 0) +
                    (alarm.LowBattery ? 1 : 0) + (alarm.PowerLockout ? 1 : 0) > 0);
                if (hasAlert is bool alertFilter)
                    query = alertFilter
                        ? query.Where(device => hasActiveAlertQuery.Any(alarm => alarm.DeviceId == device.Id))
                        : query.Where(device => !hasActiveAlertQuery.Any(alarm => alarm.DeviceId == device.Id));

                int total = await query.CountAsync(ct);
                var items = await query.OrderBy(device => device.SerialNumber)
                    .Skip(skip).Take(take)
                    .Select(device => new MeterMapPoint(device.SerialNumber,
                        device.Subscription == null ? null : device.Subscription.Subscriber.Name,
                        device.Subscription == null ? null : device.Subscription.AccountNumber,
                        device.InstallationLatitude!.Value, device.InstallationLongitude!.Value,
                        hasActiveAlertQuery.Any(alarm => alarm.DeviceId == device.Id),
                        device.OperatingUnitId, device.OperatingUnit == null ? null : device.OperatingUnit.Name,
                        device.LastSeenAt == null ? null : Format(device.LastSeenAt.Value)))
                    .ToListAsync(ct);
                return Results.Ok(new MeterMapPage(items, total, take, skip, effectiveUnitId));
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
        if (!ApiTimestampParser.TryParseInstant(from, out start) ||
            !ApiTimestampParser.TryParseInstant(to, out end))
        {
            error = "from و to باید زمان ISO 8601 با منطقهٔ زمانی باشند.";
            return false;
        }
        if (start >= end)
        {
            error = "from باید پیش از to باشد.";
            return false;
        }
        return true;
    }

    private static string Format(Instant value) => InstantPattern.ExtendedIso.Format(value);

    private sealed record ConnectionCounts(int TotalMeters, int StableMeters, int UnstableMeters, int UnknownMeters);
    public sealed record DashboardResponse(long? OperatingUnitId, int TotalMeters, int RecentlySeenMeters,
        int StableConnectionMeters, int UnstableConnectionMeters, int UnknownConnectionMeters, int RecentWithinMinutes,
        int ActiveAlarmCount, string Granularity, string From, string To,
        IReadOnlyList<ConsumptionPoint> Consumption, IReadOnlyList<RecentAlarm> RecentAlarms,
        IReadOnlyList<RecentOperation> RecentOperations);
    public sealed record ConsumptionPoint(string Period, double PositiveUsage, double ReverseUsage, double NetUsage);
    public sealed record RecentAlarm(string SerialNumber, string Timestamp, string Code, bool IsActive);
    public sealed record RecentOperation(long Id, string SerialNumber, int CommandId, byte FunctionCode,
        string Status, string? RequestedBy, string CreatedAt, string? RespondedAt);
    public sealed record MeterMapPoint(string SerialNumber, string? SubscriberName, string? AccountNumber,
        double Latitude, double Longitude, bool HasAlert, long? OperatingUnitId, string? OperatingUnitName,
        string? LastSeenAt);
    public sealed record MeterMapPage(IReadOnlyList<MeterMapPoint> Items, int Total, int Limit, int Offset,
        long? OperatingUnitId);
}
