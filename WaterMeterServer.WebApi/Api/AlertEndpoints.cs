using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Microsoft.EntityFrameworkCore;
using NodaTime;
using NodaTime.Text;
using WaterMeterServer.Domain.Entities;
using WaterMeterServer.Infrastructure.Persistence;

namespace WaterMeterServer.WebApi;

public static class AlertEndpoints
{
    public static IEndpointRouteBuilder MapAlertEndpoints(this IEndpointRouteBuilder endpoints)
    {
        endpoints.MapGroup("/api/v2").MapGet("/alerts", async (
            HttpContext http,
            WaterMeterDbContext db,
            string? view,
            string? code,
            string? serialNumber,
            long? operatingUnitId,
            string? from,
            string? to,
            int? limit,
            int? offset,
            CancellationToken ct) =>
        {
            string effectiveView = view?.Trim().ToLowerInvariant() ?? "active";
            if (effectiveView is not ("active" or "history" or "all"))
                return Results.BadRequest(new { message = "view باید active، history یا all باشد." });
            int take = limit ?? 100;
            int skip = offset ?? 0;
            if (take is < 1 or > 200 || skip is < 0 or > 1_000_000)
                return Results.BadRequest(new { message = "limit باید ۱ تا ۲۰۰ و offset باید ۰ تا ۱٬۰۰۰٬۰۰۰ باشد." });
            if (!TryParseRange(from, to, out var start, out var end, out var error))
                return Results.BadRequest(new { message = error });

            var scope = ApiAccessContext.Get(http);
            var devices = ApiAccessContext.WithinScope(db.Devices.AsNoTracking(), scope);
            if (operatingUnitId is long selectedUnitId)
            {
                if (!ApiAccessContext.CanAccessOperatingUnit(scope, selectedUnitId))
                    return Results.StatusCode(StatusCodes.Status403Forbidden);
                devices = devices.Where(device => device.OperatingUnitId == selectedUnitId);
            }
            if (!string.IsNullOrWhiteSpace(serialNumber))
                devices = devices.Where(device => device.SerialNumber == serialNumber.Trim());

            string? requestedCode = string.IsNullOrWhiteSpace(code) ? null : code.Trim();
            IQueryable<AlertRow>? activeRows = null;
            if (effectiveView is "active" or "all")
            {
                var snapshots = db.DeviceAlarmSnapshots.AsNoTracking();
                if (start is Instant activeStart)
                    snapshots = snapshots.Where(item => item.UpdatedAt >= activeStart);
                if (end is Instant activeEnd)
                    snapshots = snapshots.Where(item => item.UpdatedAt < activeEnd);
                activeRows = BuildActiveRows(snapshots, devices, requestedCode);
            }

            IQueryable<AlertRow>? historyRows = null;
            if (effectiveView is "history" or "all")
            {
                var historyQuery = db.AlarmStatusLogs.AsNoTracking()
                    .Where(log => log.LogType == "Alarm")
                    .Join(devices, log => log.DeviceId, device => device.Id,
                        (log, device) => new { Log = log, Device = device });
                if (requestedCode is not null)
                    historyQuery = historyQuery.Where(item => item.Log.Code == requestedCode);
                if (start is Instant historyStart)
                    historyQuery = historyQuery.Where(item => item.Log.Timestamp >= historyStart);
                if (end is Instant historyEnd)
                    historyQuery = historyQuery.Where(item => item.Log.Timestamp < historyEnd);
                historyRows = historyQuery.Select(item => new AlertRow
                {
                    MeterId = item.Log.DeviceId,
                    SerialNumber = item.Device.SerialNumber,
                    OperatingUnitId = item.Device.OperatingUnitId,
                    Code = item.Log.Code,
                    IsActive = item.Log.IsActive,
                    Timestamp = item.Log.Timestamp,
                    Description = item.Log.Description,
                    SortId = item.Log.Id,
                    SourceOrder = 1
                });
            }

            IQueryable<AlertRow> rows = activeRows is null ? historyRows! :
                historyRows is null ? activeRows : activeRows.Concat(historyRows);
            int total = await rows.CountAsync(ct);
            var pageRows = await rows.OrderByDescending(item => item.Timestamp)
                .ThenByDescending(item => item.SortId)
                .ThenBy(item => item.Code)
                .ThenBy(item => item.SourceOrder)
                .Skip(skip).Take(take)
                .ToListAsync(ct);
            var items = pageRows.Select(item => new GlobalAlertResponse(
                item.SourceOrder == 0 ? $"active:{item.MeterId}:{item.Code}" : $"history:{item.SortId}",
                item.MeterId, item.SerialNumber, item.OperatingUnitId, item.Code, item.IsActive,
                InstantPattern.ExtendedIso.Format(item.Timestamp), item.Description)).ToArray();
            return Results.Ok(new ApiPage<GlobalAlertResponse>(items, total, take, skip));
        });
        return endpoints;
    }

    private static IQueryable<AlertRow> BuildActiveRows(
        IQueryable<DeviceAlarmSnapshot> snapshots, IQueryable<Device> devices, string? code)
    {
        IQueryable<AlertRow>? rows = null;
        foreach (var definition in ActiveAlarmDefinitions)
        {
            if (code is not null && !string.Equals(code, definition.Code, StringComparison.Ordinal))
                continue;
            var selectedCode = definition.Code;
            var description = definition.Description;
            var matchingSnapshots = FilterActiveSnapshots(snapshots, selectedCode);
            var selectedRows = matchingSnapshots.Join(devices,
                snapshot => snapshot.DeviceId, device => device.Id,
                (snapshot, device) => new AlertRow
                {
                    MeterId = device.Id,
                    SerialNumber = device.SerialNumber,
                    OperatingUnitId = device.OperatingUnitId,
                    Code = selectedCode,
                    IsActive = true,
                    Timestamp = snapshot.UpdatedAt,
                    Description = description,
                    SortId = device.Id,
                    SourceOrder = 0
                });
            rows = rows is null ? selectedRows : rows.Concat(selectedRows);
        }

        return rows ?? snapshots.Where(_ => false).Join(devices,
            snapshot => snapshot.DeviceId, device => device.Id,
            (snapshot, device) => new AlertRow
            {
                MeterId = device.Id,
                SerialNumber = device.SerialNumber,
                OperatingUnitId = device.OperatingUnitId,
                Code = string.Empty,
                IsActive = true,
                Timestamp = snapshot.UpdatedAt,
                Description = null,
                SortId = device.Id,
                SourceOrder = 0
            });
    }

    private static IQueryable<DeviceAlarmSnapshot> FilterActiveSnapshots(
        IQueryable<DeviceAlarmSnapshot> snapshots, string code) =>
        code switch
        {
            nameof(DeviceAlarmSnapshot.PumpOff) => snapshots.Where(item => item.PumpOff),
            nameof(DeviceAlarmSnapshot.MeterRemoved) => snapshots.Where(item => item.MeterRemoved),
            nameof(DeviceAlarmSnapshot.MagneticInterference) => snapshots.Where(item => item.MagneticInterference),
            nameof(DeviceAlarmSnapshot.RelayFault) => snapshots.Where(item => item.RelayFault),
            nameof(DeviceAlarmSnapshot.EmptyPipe) => snapshots.Where(item => item.EmptyPipe),
            nameof(DeviceAlarmSnapshot.ExcitationAlarm) => snapshots.Where(item => item.ExcitationAlarm),
            nameof(DeviceAlarmSnapshot.LowSignal) => snapshots.Where(item => item.LowSignal),
            nameof(DeviceAlarmSnapshot.MeasurementError) => snapshots.Where(item => item.MeasurementError),
            nameof(DeviceAlarmSnapshot.Backflow) => snapshots.Where(item => item.Backflow),
            nameof(DeviceAlarmSnapshot.AbnormallyHighFlow) => snapshots.Where(item => item.AbnormallyHighFlow),
            nameof(DeviceAlarmSnapshot.StorageError) => snapshots.Where(item => item.StorageError),
            nameof(DeviceAlarmSnapshot.TrafficCollectionError) => snapshots.Where(item => item.TrafficCollectionError),
            nameof(DeviceAlarmSnapshot.LowBattery) => snapshots.Where(item => item.LowBattery),
            nameof(DeviceAlarmSnapshot.PowerLockout) => snapshots.Where(item => item.PowerLockout),
            _ => snapshots.Where(_ => false)
        };

    private static readonly (string Code, string Description)[] ActiveAlarmDefinitions =
    [
        (nameof(DeviceAlarmSnapshot.PumpOff), "Pump is off"),
        (nameof(DeviceAlarmSnapshot.MeterRemoved), "Meter removed"),
        (nameof(DeviceAlarmSnapshot.MagneticInterference), "Magnetic interference"),
        (nameof(DeviceAlarmSnapshot.RelayFault), "Relay fault"),
        (nameof(DeviceAlarmSnapshot.EmptyPipe), "Empty pipe"),
        (nameof(DeviceAlarmSnapshot.ExcitationAlarm), "Excitation alarm"),
        (nameof(DeviceAlarmSnapshot.LowSignal), "Low signal"),
        (nameof(DeviceAlarmSnapshot.MeasurementError), "Measurement error"),
        (nameof(DeviceAlarmSnapshot.Backflow), "Backflow"),
        (nameof(DeviceAlarmSnapshot.AbnormallyHighFlow), "Abnormally high flow"),
        (nameof(DeviceAlarmSnapshot.StorageError), "Storage error"),
        (nameof(DeviceAlarmSnapshot.TrafficCollectionError), "Traffic collection error"),
        (nameof(DeviceAlarmSnapshot.LowBattery), "Low battery"),
        (nameof(DeviceAlarmSnapshot.PowerLockout), "Power lockout")
    ];

    private static bool TryParseRange(string? from, string? to, out Instant? start, out Instant? end,
        out string? error)
    {
        start = null;
        end = null;
        error = null;
        if (!string.IsNullOrWhiteSpace(from))
        {
            if (!ApiTimestampParser.TryParseInstant(from, out var parsed))
            { error = "from باید زمان ISO 8601 با منطقهٔ زمانی باشد."; return false; }
            start = parsed;
        }
        if (!string.IsNullOrWhiteSpace(to))
        {
            if (!ApiTimestampParser.TryParseInstant(to, out var parsed))
            { error = "to باید زمان ISO 8601 با منطقهٔ زمانی باشد."; return false; }
            end = parsed;
        }
        if (start is Instant fromInstant && end is Instant toInstant && fromInstant >= toInstant)
        { error = "from باید پیش از to باشد."; return false; }
        return true;
    }

    private sealed class AlertRow
    {
        public long MeterId { get; init; }
        public string SerialNumber { get; init; } = string.Empty;
        public long? OperatingUnitId { get; init; }
        public string Code { get; init; } = string.Empty;
        public bool IsActive { get; init; }
        public Instant Timestamp { get; init; }
        public string? Description { get; init; }
        public long SortId { get; init; }
        public int SourceOrder { get; init; }
    }

    public sealed record GlobalAlertResponse(string Id, long MeterId, string SerialNumber,
        long? OperatingUnitId, string Code, bool IsActive, string Timestamp, string? Description);
}
