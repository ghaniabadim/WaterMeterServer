using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Microsoft.EntityFrameworkCore;
using NodaTime;
using NodaTime.Text;
using WaterMeterServer.Domain.Entities;
using WaterMeterServer.Infrastructure.Persistence;

namespace WaterMeterServer.WebApi;

public static class MeterMonitoringEndpoints
{
    public static IEndpointRouteBuilder MapMeterMonitoringEndpoints(this IEndpointRouteBuilder endpoints)
    {
        foreach (var api in new[] { endpoints.MapGroup("/api"), endpoints.MapGroup("/api/v1"), endpoints.MapGroup("/api/v2") })
        {
            api.MapGet("/meters/{serialNumber}/monitoring", async (HttpContext http,
                string serialNumber, WaterMeterDbContext db, CancellationToken ct) =>
            {
                var device = await ApiAccessContext.WithinScope(db.Devices.AsNoTracking(), ApiAccessContext.Get(http))
                    .Include(item => item.AlarmSnapshot)
                    .Include(item => item.DailyFrozenSnapshot)
                    .SingleOrDefaultAsync(item => item.SerialNumber == serialNumber, ct);
                if (device is null) return Results.NotFound(new { message = "کنتور با این سریال پیدا نشد." });

                var latest = await db.TelemetryRecords.AsNoTracking()
                    .Where(item => item.DeviceId == device.Id)
                    .OrderByDescending(item => item.RecordedAt)
                    .Select(item => new TelemetryResponse(Format(item.RecordedAt), Format(item.TerminalTime),
                        item.MainVoltage, item.BackupVoltage, item.SignalStrength,
                        item.PositiveCumulative, item.ReverseCumulative, item.InstantaneousFlow,
                        item.RemainingAmount, item.PumpRunningTime, item.RemainingAllowance,
                        item.AdditionalUsage, item.MaxDailyTraffic, item.AvgDailyFlowRate,
                        item.CurrentPeriodAllowedVolumeLiters))
                    .FirstOrDefaultAsync(ct);
                var valveSnapshot = await db.DeviceSettingSnapshots.AsNoTracking()
                    .Where(item => item.DeviceId == device.Id && item.CommandId == 0x70DA)
                    .Select(item => new { item.RawValue, item.ObservedAt })
                    .SingleOrDefaultAsync(ct);
                ValveStateResponse? valveState = null;
                if (valveSnapshot is not null && valveSnapshot.RawValue.Length == 1 &&
                    valveSnapshot.RawValue[0] <= 2)
                {
                    byte code = valveSnapshot.RawValue[0];
                    string label = code switch
                    {
                        0 => "Exit Lock",
                        1 => "Lock Open (Valve Closed)",
                        2 => "Lock Closed (Valve Open)",
                        _ => throw new InvalidOperationException()
                    };
                    valveState = new ValveStateResponse(code, label, Format(valveSnapshot.ObservedAt));
                }
                return Results.Ok(new MeterMonitoringResponse(
                    device.Id, device.SerialNumber, device.Status, Format(device.LastSeenAt),
                    device.AlarmSnapshot is null ? null : device.AlarmSnapshot.PumpOff,
                    device.AlarmSnapshot is null ? null : device.AlarmSnapshot.ExternalPowerConnected,
                    valveState,
                    device.LastMainVoltage, device.LastBackupVoltage, device.LastSignalStrength,
                    device.LastPositiveCumulative, device.LastReverseCumulative,
                    device.LastInstantaneousFlow, device.LastRemainingAmount,
                    device.LastPumpRunningTime, latest,
                    device.DailyFrozenSnapshot is null ? null : new FrozenResponse(
                        Format(device.DailyFrozenSnapshot.FrozenAt),
                        device.DailyFrozenSnapshot.PositiveCumulative,
                        device.DailyFrozenSnapshot.ReverseCumulative),
                    ToActiveAlarms(device.AlarmSnapshot),
                    Format(device.AlarmSnapshot?.UpdatedAt),
                    device.LastCurrentPeriodAllowedVolumeLiters));
            });

            api.MapGet("/meters/{serialNumber}/telemetry", async (HttpContext http,
                string serialNumber, WaterMeterDbContext db, string? from, string? to,
                int? limit, int? offset, CancellationToken ct) =>
            {
                var deviceId = await ResolveDeviceIdAsync(http, serialNumber, db, ct);
                if (deviceId is null) return Results.NotFound(new { message = "کنتور با این سریال پیدا نشد." });
                if (!TryValidateRange(from, to, out var start, out var end, out var error))
                    return Results.BadRequest(new { message = error });
                if (!TryValidatePage(limit, offset, out int take, out int skip, out error))
                    return Results.BadRequest(new { message = error });

                var query = db.TelemetryRecords.AsNoTracking().Where(item => item.DeviceId == deviceId);
                if (start is Instant fromInstant) query = query.Where(item => item.RecordedAt >= fromInstant);
                if (end is Instant toInstant) query = query.Where(item => item.RecordedAt < toInstant);
                int total = await query.CountAsync(ct);
                var items = await query.OrderByDescending(item => item.RecordedAt)
                    .Skip(skip).Take(take)
                    .Select(item => new TelemetryResponse(Format(item.RecordedAt), Format(item.TerminalTime),
                        item.MainVoltage, item.BackupVoltage, item.SignalStrength,
                        item.PositiveCumulative, item.ReverseCumulative, item.InstantaneousFlow,
                        item.RemainingAmount, item.PumpRunningTime, item.RemainingAllowance,
                        item.AdditionalUsage, item.MaxDailyTraffic, item.AvgDailyFlowRate,
                        item.CurrentPeriodAllowedVolumeLiters))
                    .ToListAsync(ct);
                return Results.Ok(new Page<TelemetryResponse>(items, total, take, skip));
            });

            api.MapGet("/meters/{serialNumber}/usage", async (HttpContext http,
                string serialNumber, WaterMeterDbContext db, string? granularity,
                string? from, string? to, int? limit, int? offset, CancellationToken ct) =>
            {
                var deviceId = await ResolveDeviceIdAsync(http, serialNumber, db, ct);
                if (deviceId is null) return Results.NotFound(new { message = "کنتور با این سریال پیدا نشد." });
                if (!TryValidateRange(from, to, out var start, out var end, out var error, required: true))
                    return Results.BadRequest(new { message = error });
                if (!TryValidatePage(limit, offset, out int take, out int skip, out error))
                    return Results.BadRequest(new { message = error });
                string resolution = granularity?.Trim().ToLowerInvariant() ?? "";
                if (resolution is not ("hourly" or "daily" or "monthly"))
                    return Results.BadRequest(new { message = "granularity باید hourly، daily یا monthly باشد." });
                var startInstant = start!.Value;
                var endInstant = end!.Value;

                if (resolution == "hourly")
                {
                    var query = db.HourlyWaterUsages.AsNoTracking().Where(item => item.DeviceId == deviceId &&
                        item.HourStart >= startInstant && item.HourStart < endInstant);
                    int total = await query.CountAsync(ct);
                    var items = await query.OrderBy(item => item.HourStart).Skip(skip).Take(take)
                        .Select(item => new UsageResponse(InstantPattern.ExtendedIso.Format(item.HourStart),
                            Format(item.FirstReadingAt), Format(item.LastReadingAt), item.InitialPositiveCumulative,
                            item.FinalPositiveCumulative, item.InitialReverseCumulative,
                            item.FinalReverseCumulative, item.PositiveUsage, item.ReverseUsage,
                            item.NetUsage, item.SampleCount))
                        .ToListAsync(ct);
                    return Results.Ok(new Page<UsageResponse>(items, total, take, skip));
                }

                if (resolution == "daily")
                {
                    var query = db.DailyWaterUsages.AsNoTracking().Where(item => item.DeviceId == deviceId &&
                        item.FirstReadingAt < endInstant && item.LastReadingAt >= startInstant);
                    int total = await query.CountAsync(ct);
                    var items = await query.OrderBy(item => item.UsageDate).Skip(skip).Take(take)
                        .Select(item => new UsageResponse(item.UsageDate.ToString("yyyy-MM-dd", null),
                            Format(item.FirstReadingAt), Format(item.LastReadingAt), item.InitialPositiveCumulative,
                            item.FinalPositiveCumulative, item.InitialReverseCumulative,
                            item.FinalReverseCumulative, item.PositiveUsage, item.ReverseUsage,
                            item.NetUsage, item.SampleCount))
                        .ToListAsync(ct);
                    return Results.Ok(new Page<UsageResponse>(items, total, take, skip));
                }

                var monthlyQuery = db.MonthlyWaterUsages.AsNoTracking().Where(item => item.DeviceId == deviceId &&
                    item.FirstReadingAt < endInstant && item.LastReadingAt >= startInstant);
                int monthlyTotal = await monthlyQuery.CountAsync(ct);
                var monthlyItems = await monthlyQuery.OrderBy(item => item.UsageYear)
                    .ThenBy(item => item.UsageMonth).Skip(skip).Take(take)
                    .Select(item => new UsageResponse(
                        item.UsageYear.ToString("D4") + "-" + item.UsageMonth.ToString("D2"),
                        Format(item.FirstReadingAt), Format(item.LastReadingAt), item.InitialPositiveCumulative,
                        item.FinalPositiveCumulative, item.InitialReverseCumulative,
                        item.FinalReverseCumulative, item.PositiveUsage, item.ReverseUsage,
                        item.NetUsage, item.SampleCount))
                    .ToListAsync(ct);
                return Results.Ok(new Page<UsageResponse>(monthlyItems, monthlyTotal, take, skip));
            });

            api.MapGet("/meters/{serialNumber}/alarms", async (HttpContext http,
                string serialNumber, WaterMeterDbContext db, int? limit, int? offset, CancellationToken ct) =>
            {
                var deviceId = await ResolveDeviceIdAsync(http, serialNumber, db, ct);
                if (deviceId is null) return Results.NotFound(new { message = "کنتور با این سریال پیدا نشد." });
                if (!TryValidatePage(limit, offset, out int take, out int skip, out var error))
                    return Results.BadRequest(new { message = error });
                var snapshot = await db.DeviceAlarmSnapshots.AsNoTracking()
                    .SingleOrDefaultAsync(item => item.DeviceId == deviceId, ct);
                var query = db.AlarmStatusLogs.AsNoTracking()
                    .Where(item => item.DeviceId == deviceId && item.LogType == "Alarm");
                int total = await query.CountAsync(ct);
                var history = await query.OrderByDescending(item => item.Timestamp).ThenByDescending(item => item.Id)
                    .Skip(skip).Take(take)
                    .Select(item => new AlarmHistoryResponse(Format(item.Timestamp), item.Code,
                        item.IsActive, item.Description))
                    .ToListAsync(ct);
                return Results.Ok(new AlarmResponse(ToActiveAlarms(snapshot), Format(snapshot?.UpdatedAt),
                    new Page<AlarmHistoryResponse>(history, total, take, skip)));
            });

            api.MapGet("/meters/{serialNumber}/events", async (HttpContext http,
                string serialNumber, WaterMeterDbContext db, int? limit, int? offset, CancellationToken ct) =>
            {
                var deviceId = await ResolveDeviceIdAsync(http, serialNumber, db, ct);
                if (deviceId is null) return Results.NotFound(new { message = "کنتور با این سریال پیدا نشد." });
                if (!TryValidatePage(limit, offset, out int take, out int skip, out var error))
                    return Results.BadRequest(new { message = error });
                var query = db.AlarmStatusLogs.AsNoTracking()
                    .Where(item => item.DeviceId == deviceId && item.LogType == "Event");
                int total = await query.CountAsync(ct);
                var items = await query.OrderByDescending(item => item.Timestamp).ThenByDescending(item => item.Id)
                    .Skip(skip).Take(take)
                    .Select(item => new EventResponse(Format(item.Timestamp), item.Code, item.Description))
                    .ToListAsync(ct);
                return Results.Ok(new Page<EventResponse>(items, total, take, skip));
            });
        }
        return endpoints;
    }

    private static async Task<long?> ResolveDeviceIdAsync(HttpContext http, string serialNumber,
        WaterMeterDbContext db, CancellationToken ct) =>
        await ApiAccessContext.WithinScope(db.Devices.AsNoTracking(), ApiAccessContext.Get(http))
            .Where(item => item.SerialNumber == serialNumber)
            .Select(item => (long?)item.Id)
            .SingleOrDefaultAsync(ct);

    private static bool TryValidateRange(string? from, string? to, out Instant? start, out Instant? end,
        out string? error, bool required = false)
    {
        start = null;
        end = null;
        error = null;
        if (required && (string.IsNullOrWhiteSpace(from) || string.IsNullOrWhiteSpace(to)))
        {
            error = "پارامترهای from و to الزامی هستند.";
            return false;
        }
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
        {
            error = "from باید پیش از to باشد.";
            return false;
        }
        return true;
    }

    private static string Format(Instant value) => InstantPattern.ExtendedIso.Format(value);
    private static string? Format(Instant? value) => value is Instant instant ? Format(instant) : null;

    private static bool TryValidatePage(int? limit, int? offset, out int take, out int skip, out string? error)
    {
        take = limit ?? 100;
        skip = offset ?? 0;
        error = take is < 1 or > 200 || skip < 0
            ? "limit باید ۱ تا ۲۰۰ و offset غیرمنفی باشد."
            : null;
        return error is null;
    }

    private static IReadOnlyList<string> ToActiveAlarms(DeviceAlarmSnapshot? snapshot)
    {
        if (snapshot is null) return Array.Empty<string>();
        var alarms = new List<string>();
        if (snapshot.PumpOff) alarms.Add(nameof(snapshot.PumpOff));
        if (snapshot.MeterRemoved) alarms.Add(nameof(snapshot.MeterRemoved));
        if (snapshot.MagneticInterference) alarms.Add(nameof(snapshot.MagneticInterference));
        if (snapshot.RelayFault) alarms.Add(nameof(snapshot.RelayFault));
        if (snapshot.EmptyPipe) alarms.Add(nameof(snapshot.EmptyPipe));
        if (snapshot.ExcitationAlarm) alarms.Add(nameof(snapshot.ExcitationAlarm));
        if (snapshot.LowSignal) alarms.Add(nameof(snapshot.LowSignal));
        if (snapshot.MeasurementError) alarms.Add(nameof(snapshot.MeasurementError));
        if (snapshot.Backflow) alarms.Add(nameof(snapshot.Backflow));
        if (snapshot.AbnormallyHighFlow) alarms.Add(nameof(snapshot.AbnormallyHighFlow));
        if (snapshot.StorageError) alarms.Add(nameof(snapshot.StorageError));
        if (snapshot.TrafficCollectionError) alarms.Add(nameof(snapshot.TrafficCollectionError));
        if (snapshot.LowBattery) alarms.Add(nameof(snapshot.LowBattery));
        if (snapshot.PowerLockout) alarms.Add(nameof(snapshot.PowerLockout));
        return alarms;
    }

    public sealed record Page<T>(IReadOnlyList<T> Items, int Total, int Limit, int Offset);
    public sealed record MeterMonitoringResponse(long Id, string SerialNumber, short Status,
        string? LastSeenAt, bool? PumpOff, bool? ExternalPowerConnected, ValveStateResponse? ValveState,
        double? MainVoltage, double? BackupVoltage, int? SignalStrength,
        double? PositiveCumulative, double? ReverseCumulative, double? InstantaneousFlow,
        double? RemainingAmount, long? PumpRunningTime, TelemetryResponse? LatestTelemetry,
        FrozenResponse? LatestDailyFrozen, IReadOnlyList<string> ActiveAlarms, string? AlarmSnapshotAt,
        double? CurrentPeriodAllowedVolumeLiters = null);
    public sealed record ValveStateResponse(int Code, string Label, string ObservedAt);
    public sealed record TelemetryResponse(string RecordedAt, string TerminalTime,
        double MainVoltage, double BackupVoltage, int SignalStrength, double PositiveCumulative,
        double ReverseCumulative, double InstantaneousFlow, double RemainingAmount,
        uint PumpRunningTime, double RemainingAllowance, double AdditionalUsage,
        double MaxDailyTraffic, double AvgDailyFlowRate, double? CurrentPeriodAllowedVolumeLiters = null);
    public sealed record FrozenResponse(string FrozenAt, double PositiveCumulative, double ReverseCumulative);
    public sealed record UsageResponse(string Period, string FirstReadingAt, string LastReadingAt,
        double InitialPositiveCumulative, double FinalPositiveCumulative,
        double InitialReverseCumulative, double FinalReverseCumulative,
        double PositiveUsage, double ReverseUsage, double NetUsage, int SampleCount);
    public sealed record AlarmResponse(IReadOnlyList<string> Active, string? UpdatedAt,
        Page<AlarmHistoryResponse> History);
    public sealed record AlarmHistoryResponse(string Timestamp, string Code, bool IsActive, string? Description);
    public sealed record EventResponse(string Timestamp, string Code, string? Description);
}
