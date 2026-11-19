using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Microsoft.EntityFrameworkCore;
using NodaTime;
using NodaTime.Text;
using WaterMeterServer.Domain.Entities;
using WaterMeterServer.Infrastructure.Persistence;

namespace WorkerService.Api;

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

            int activeTotal = 0;
            List<AlertRow> activeRows = [];
            if (effectiveView is "active" or "all")
            {
                var joined = db.DeviceAlarmSnapshots.AsNoTracking()
                    .Join(devices, snapshot => snapshot.DeviceId, device => device.Id,
                        (snapshot, device) => new { Snapshot = snapshot, Device = device });
                if (start is Instant activeStart)
                    joined = joined.Where(item => item.Snapshot.UpdatedAt >= activeStart);
                if (end is Instant activeEnd)
                    joined = joined.Where(item => item.Snapshot.UpdatedAt < activeEnd);

                if (!string.IsNullOrWhiteSpace(code))
                {
                    joined = code.Trim() switch
                    {
                        nameof(DeviceAlarmSnapshot.PumpOff) => joined.Where(item => item.Snapshot.PumpOff),
                        nameof(DeviceAlarmSnapshot.MeterRemoved) => joined.Where(item => item.Snapshot.MeterRemoved),
                        nameof(DeviceAlarmSnapshot.MagneticInterference) => joined.Where(item => item.Snapshot.MagneticInterference),
                        nameof(DeviceAlarmSnapshot.RelayFault) => joined.Where(item => item.Snapshot.RelayFault),
                        nameof(DeviceAlarmSnapshot.EmptyPipe) => joined.Where(item => item.Snapshot.EmptyPipe),
                        nameof(DeviceAlarmSnapshot.ExcitationAlarm) => joined.Where(item => item.Snapshot.ExcitationAlarm),
                        nameof(DeviceAlarmSnapshot.LowSignal) => joined.Where(item => item.Snapshot.LowSignal),
                        nameof(DeviceAlarmSnapshot.MeasurementError) => joined.Where(item => item.Snapshot.MeasurementError),
                        nameof(DeviceAlarmSnapshot.Backflow) => joined.Where(item => item.Snapshot.Backflow),
                        nameof(DeviceAlarmSnapshot.AbnormallyHighFlow) => joined.Where(item => item.Snapshot.AbnormallyHighFlow),
                        nameof(DeviceAlarmSnapshot.StorageError) => joined.Where(item => item.Snapshot.StorageError),
                        nameof(DeviceAlarmSnapshot.TrafficCollectionError) => joined.Where(item => item.Snapshot.TrafficCollectionError),
                        nameof(DeviceAlarmSnapshot.LowBattery) => joined.Where(item => item.Snapshot.LowBattery),
                        nameof(DeviceAlarmSnapshot.PowerLockout) => joined.Where(item => item.Snapshot.PowerLockout),
                        _ => joined.Where(_ => false)
                    };
                    activeTotal = await joined.CountAsync(ct);
                }
                else
                {
                    activeTotal = await joined.SumAsync(item =>
                        (item.Snapshot.PumpOff ? 1 : 0) + (item.Snapshot.MeterRemoved ? 1 : 0) +
                        (item.Snapshot.MagneticInterference ? 1 : 0) + (item.Snapshot.RelayFault ? 1 : 0) +
                        (item.Snapshot.EmptyPipe ? 1 : 0) + (item.Snapshot.ExcitationAlarm ? 1 : 0) +
                        (item.Snapshot.LowSignal ? 1 : 0) + (item.Snapshot.MeasurementError ? 1 : 0) +
                        (item.Snapshot.Backflow ? 1 : 0) + (item.Snapshot.AbnormallyHighFlow ? 1 : 0) +
                        (item.Snapshot.StorageError ? 1 : 0) + (item.Snapshot.TrafficCollectionError ? 1 : 0) +
                        (item.Snapshot.LowBattery ? 1 : 0) + (item.Snapshot.PowerLockout ? 1 : 0), ct);
                    joined = joined.Where(item => item.Snapshot.PumpOff || item.Snapshot.MeterRemoved ||
                        item.Snapshot.MagneticInterference || item.Snapshot.RelayFault || item.Snapshot.EmptyPipe ||
                        item.Snapshot.ExcitationAlarm || item.Snapshot.LowSignal || item.Snapshot.MeasurementError ||
                        item.Snapshot.Backflow || item.Snapshot.AbnormallyHighFlow || item.Snapshot.StorageError ||
                        item.Snapshot.TrafficCollectionError || item.Snapshot.LowBattery || item.Snapshot.PowerLockout);
                }

                int snapshotTake = Math.Min(activeTotal, checked(skip + take));
                var snapshots = await joined.OrderByDescending(item => item.Snapshot.UpdatedAt)
                    .ThenByDescending(item => item.Device.Id).Take(snapshotTake)
                    .Select(item => new ActiveSnapshot(item.Device.Id, item.Device.SerialNumber,
                        item.Device.OperatingUnitId, item.Snapshot.UpdatedAt,
                        item.Snapshot.PumpOff, item.Snapshot.MeterRemoved, item.Snapshot.MagneticInterference,
                        item.Snapshot.RelayFault, item.Snapshot.EmptyPipe, item.Snapshot.ExcitationAlarm,
                        item.Snapshot.LowSignal, item.Snapshot.MeasurementError, item.Snapshot.Backflow,
                        item.Snapshot.AbnormallyHighFlow, item.Snapshot.StorageError,
                        item.Snapshot.TrafficCollectionError, item.Snapshot.LowBattery, item.Snapshot.PowerLockout))
                    .ToListAsync(ct);
                activeRows = snapshots.SelectMany(ExpandActiveSnapshot)
                    .Where(item => string.IsNullOrWhiteSpace(code) || item.Code == code.Trim())
                    .ToList();
            }

            int historyTotal = 0;
            List<AlertRow> historyRows = [];
            if (effectiveView is "history" or "all")
            {
                var historyQuery = db.AlarmStatusLogs.AsNoTracking()
                    .Where(log => log.LogType == "Alarm")
                    .Join(devices, log => log.DeviceId, device => device.Id,
                        (log, device) => new { Log = log, Device = device });
                if (!string.IsNullOrWhiteSpace(code))
                    historyQuery = historyQuery.Where(item => item.Log.Code == code.Trim());
                if (start is Instant historyStart)
                    historyQuery = historyQuery.Where(item => item.Log.Timestamp >= historyStart);
                if (end is Instant historyEnd)
                    historyQuery = historyQuery.Where(item => item.Log.Timestamp < historyEnd);
                historyTotal = await historyQuery.CountAsync(ct);
                var historyPage = effectiveView == "history"
                    ? historyQuery.OrderByDescending(item => item.Log.Timestamp)
                        .ThenByDescending(item => item.Log.Id).Skip(skip).Take(take)
                    : historyQuery.OrderByDescending(item => item.Log.Timestamp)
                        .ThenByDescending(item => item.Log.Id).Take(checked(skip + take));
                historyRows = await historyPage.Select(item => new AlertRow("history:" + item.Log.Id,
                        item.Log.DeviceId, item.Device.SerialNumber, item.Device.OperatingUnitId,
                        item.Log.Code, item.Log.IsActive, item.Log.Timestamp, item.Log.Description, item.Log.Id))
                    .ToListAsync(ct);
            }

            int total = activeTotal + historyTotal;
            IEnumerable<AlertRow> pageRows = effectiveView == "history"
                ? historyRows
                : activeRows.Concat(historyRows)
                    .OrderByDescending(item => item.Timestamp)
                    .ThenByDescending(item => item.SortId)
                    .ThenBy(item => item.Code)
                    .ThenBy(item => item.Id)
                    .Skip(skip).Take(take);
            var items = pageRows.Select(item => new GlobalAlertResponse(item.Id, item.MeterId,
                item.SerialNumber, item.OperatingUnitId, item.Code, item.IsActive,
                InstantPattern.ExtendedIso.Format(item.Timestamp), item.Description)).ToArray();
            return Results.Ok(new ApiPage<GlobalAlertResponse>(items, total, take, skip));
        });
        return endpoints;
    }

    private static IEnumerable<AlertRow> ExpandActiveSnapshot(ActiveSnapshot snapshot)
    {
        if (snapshot.PumpOff) yield return Active(snapshot, nameof(snapshot.PumpOff), "Pump is off");
        if (snapshot.MeterRemoved) yield return Active(snapshot, nameof(snapshot.MeterRemoved), "Meter removed");
        if (snapshot.MagneticInterference) yield return Active(snapshot, nameof(snapshot.MagneticInterference), "Magnetic interference");
        if (snapshot.RelayFault) yield return Active(snapshot, nameof(snapshot.RelayFault), "Relay fault");
        if (snapshot.EmptyPipe) yield return Active(snapshot, nameof(snapshot.EmptyPipe), "Empty pipe");
        if (snapshot.ExcitationAlarm) yield return Active(snapshot, nameof(snapshot.ExcitationAlarm), "Excitation alarm");
        if (snapshot.LowSignal) yield return Active(snapshot, nameof(snapshot.LowSignal), "Low signal");
        if (snapshot.MeasurementError) yield return Active(snapshot, nameof(snapshot.MeasurementError), "Measurement error");
        if (snapshot.Backflow) yield return Active(snapshot, nameof(snapshot.Backflow), "Backflow");
        if (snapshot.AbnormallyHighFlow) yield return Active(snapshot, nameof(snapshot.AbnormallyHighFlow), "Abnormally high flow");
        if (snapshot.StorageError) yield return Active(snapshot, nameof(snapshot.StorageError), "Storage error");
        if (snapshot.TrafficCollectionError) yield return Active(snapshot, nameof(snapshot.TrafficCollectionError), "Traffic collection error");
        if (snapshot.LowBattery) yield return Active(snapshot, nameof(snapshot.LowBattery), "Low battery");
        if (snapshot.PowerLockout) yield return Active(snapshot, nameof(snapshot.PowerLockout), "Power lockout");
    }

    private static AlertRow Active(ActiveSnapshot snapshot, string code, string description) =>
        new($"active:{snapshot.MeterId}:{code}", snapshot.MeterId, snapshot.SerialNumber,
            snapshot.OperatingUnitId, code, true, snapshot.Timestamp, description, snapshot.MeterId);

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

    private sealed record ActiveSnapshot(long MeterId, string SerialNumber, long? OperatingUnitId,
        Instant Timestamp, bool PumpOff, bool MeterRemoved, bool MagneticInterference, bool RelayFault,
        bool EmptyPipe, bool ExcitationAlarm, bool LowSignal, bool MeasurementError, bool Backflow,
        bool AbnormallyHighFlow, bool StorageError, bool TrafficCollectionError, bool LowBattery, bool PowerLockout);

    private sealed record AlertRow(string Id, long MeterId, string SerialNumber, long? OperatingUnitId,
        string Code, bool IsActive, Instant Timestamp, string? Description, long SortId);

    public sealed record GlobalAlertResponse(string Id, long MeterId, string SerialNumber,
        long? OperatingUnitId, string Code, bool IsActive, string Timestamp, string? Description);
}
