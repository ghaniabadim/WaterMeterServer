using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Microsoft.EntityFrameworkCore;
using WaterMeterServer.Domain.Models;
using WaterMeterServer.Domain.Entities;
using WaterMeterServer.Infrastructure.Persistence;
using NodaTime.Text;

namespace WorkerService.Api;

public static class MeterEndpoints
{
    public static IEndpointRouteBuilder MapMeterEndpoints(this IEndpointRouteBuilder endpoints)
    {
        foreach (var api in new[] { endpoints.MapGroup("/api"), endpoints.MapGroup("/api/v1") })
        {
            api.MapGet("/communication-modules", () => Results.Ok(CommunicationModules));

            api.MapGet("/meter-models", async (WaterMeterDbContext db, CancellationToken ct) =>
            {
                var models = await db.DeviceModels.AsNoTracking()
                    .Where(model => model.IsActive && model.IsProtocolSupported)
                    .Where(model => model.TechnologyCode == "electromagnetic")
                    .Include(model => model.Capabilities)
                    .OrderBy(model => model.Name)
                    .Select(model => new DeviceModelResponse(model.Code, model.Name,
                        model.TechnologyCode, model.ProtocolProfileCode, model.IsProtocolSupported,
                        model.Capabilities.Select(capability => capability.Code).OrderBy(code => code).ToArray()))
                    .ToListAsync(ct);
                return Results.Ok(models);
            });

            api.MapPost("/meters", async (HttpContext http, CreateMeterRequest request,
                WaterMeterDbContext db, CancellationToken ct) =>
            {
                var scope = ApiAccessContext.Get(http);
                if (!scope.CanWrite && !scope.HasPermission("meters.manage")) return Results.StatusCode(StatusCodes.Status403Forbidden);
                if (!TryValidateSerial(request.SerialNumber, out var serial))
                    return Results.BadRequest(new { message = "شمارهٔ سریال باید ۱ تا ۳۴ رقم باشد." });
                if (await db.Devices.AnyAsync(device => device.SerialNumber == serial, ct))
                    return Results.Conflict(new { message = "این کنتور قبلاً ثبت شده است." });

                Tenant? tenant;
                if (scope.TenantId is long scopedTenantId)
                {
                    tenant = await db.Tenants.AsNoTracking().SingleOrDefaultAsync(item =>
                        item.Id == scopedTenantId && item.Status == TenantStatus.Active, ct);
                    if (request.TenantCode is not null &&
                        !string.Equals(request.TenantCode, tenant?.Code, StringComparison.Ordinal))
                        return Results.NotFound(new { message = "Tenant در محدودهٔ دسترسی نیست." });
                }
                else
                {
                    tenant = string.IsNullOrWhiteSpace(request.TenantCode) ? null :
                        await db.Tenants.AsNoTracking().SingleOrDefaultAsync(item =>
                            item.Code == request.TenantCode && item.Status == TenantStatus.Active, ct);
                }
                if (tenant is null)
                    return Results.BadRequest(new { message = "Tenant فعال و یکتا الزامی است." });

                string modelCode = string.IsNullOrWhiteSpace(request.ModelCode)
                    ? DefaultDeviceModelCode
                    : request.ModelCode.Trim();
                var deviceModel = await db.DeviceModels.AsNoTracking()
                    .Include(model => model.Capabilities)
                    .SingleOrDefaultAsync(model => model.Code == modelCode && model.IsActive &&
                        model.IsProtocolSupported && model.TechnologyCode == "electromagnetic", ct);
                if (deviceModel is null)
                    return Results.BadRequest(new { message = "مدل فعال کنتور پیدا نشد." });

                OperatingUnit? unit = null;
                if (request.OperatingUnitId is long unitId)
                {
                    unit = await ApiAccessContext.WithinScope(db.OperatingUnits.AsNoTracking(), scope)
                        .SingleOrDefaultAsync(item => item.Id == unitId && item.TenantId == tenant.Id, ct);
                    if (unit is null)
                        return Results.NotFound(new { message = "واحد بهره‌برداری در محدودهٔ دسترسی نیست." });
                }
                if (scope.ActiveOperatingUnitId is long activeUnitId && unit?.Id != activeUnitId ||
                    scope.AllowedOperatingUnitIds is { } allowedIds &&
                    (unit is null || !allowedIds.Contains(unit.Id)))
                    return Results.Forbid();

                db.Attach(deviceModel);
                var device = new Device
                {
                    SerialNumber = serial,
                    Status = (short)DeviceStatus.Active,
                    TenantId = tenant.Id,
                    OperatingUnitId = unit?.Id,
                    DeviceModelId = deviceModel.Id,
                    DeviceModel = deviceModel,
                    CommunicationModuleCode = NormalizeModuleCode(request.CommunicationModuleCode),
                    CommunicationIccid = NormalizeIccid(request.CommunicationIccid)
                };
                if (!TryValidateCommunication(device.CommunicationModuleCode, device.CommunicationIccid, out var communicationError))
                    return Results.BadRequest(new { message = communicationError });
                db.Devices.Add(device);
                try
                {
                    await db.SaveChangesAsync(ct);
                }
                catch (DbUpdateException)
                {
                    db.Entry(device).State = EntityState.Detached;
                    if (await db.Devices.AsNoTracking().AnyAsync(item => item.SerialNumber == serial, ct))
                        return Results.Conflict(new { message = "این کنتور قبلاً ثبت شده است." });
                    throw;
                }
                await ApiAccessContext.AuditSensitiveOperationAsync(db, http, "meter.create", serial,
                    new { device.Id, device.TenantId, device.OperatingUnitId }, ct);
                return Results.Created($"/api/v1/meters/{Uri.EscapeDataString(serial)}", ToResponse(device));
            });

            api.MapGet("/meters", async (HttpContext http, WaterMeterDbContext db,
                IConfiguration configuration,
                string? search, short? status, long? operatingUnitId, long? subscriberId,
                string? communicationModuleCode, bool? recentlySeen, int? recentWithinMinutes,
                string? sortBy, string? sortDirection, int? limit, int? offset,
                CancellationToken ct) =>
            {
                var scope = ApiAccessContext.Get(http);
                int take = limit ?? 100;
                int skip = offset ?? 0;
                if (take is < 1 or > 200 || skip < 0)
                    return Results.BadRequest(new { message = "limit باید ۱ تا ۲۰۰ و offset غیرمنفی باشد." });
                int? effectiveRecentWithinMinutes = recentWithinMinutes ??
                    configuration.GetValue<int?>("Dashboard:RecentlySeenWithinMinutes");
                if (effectiveRecentWithinMinutes is < 1 or > 10080 ||
                    recentlySeen is not null && effectiveRecentWithinMinutes is null)
                    return Results.BadRequest(new { message = "recentWithinMinutes برای فیلتر اتصال باید ۱ تا ۱۰۰۸۰ باشد." });
                string sort = string.IsNullOrWhiteSpace(sortBy) ? "serialNumber" : sortBy.Trim();
                string direction = string.IsNullOrWhiteSpace(sortDirection) ? "asc" : sortDirection.Trim();
                if (sort is not ("serialNumber" or "status" or "lastSeenAt") ||
                    direction is not ("asc" or "desc"))
                    return Results.BadRequest(new { message = "sortBy یا sortDirection معتبر نیست." });
                var query = ApiAccessContext.WithinScope(db.Devices.AsNoTracking(), scope);
                if (!string.IsNullOrWhiteSpace(search))
                {
                    var value = search.Trim();
                    if (value.Length > 100) return Results.BadRequest(new { message = "search حداکثر ۱۰۰ نویسه باشد." });
                    query = query.Where(device => EF.Functions.ILike(device.SerialNumber, $"%{value}%") ||
                        device.Subscription != null &&
                        (EF.Functions.ILike(device.Subscription.AccountNumber, $"%{value}%") ||
                         EF.Functions.ILike(device.Subscription.Subscriber.Name, $"%{value}%")));
                }
                if (status is short requestedStatus) query = query.Where(device => device.Status == requestedStatus);
                if (subscriberId is long requestedSubscriber)
                    query = query.Where(device => device.Subscription != null &&
                        device.Subscription.SubscriberId == requestedSubscriber);
                if (!string.IsNullOrWhiteSpace(communicationModuleCode))
                {
                    var moduleCode = NormalizeModuleCode(communicationModuleCode);
                    if (!CommunicationModules.Any(module => module.Code == moduleCode))
                        return Results.BadRequest(new { message = "نوع ماژول ارتباطی پشتیبانی نمی‌شود." });
                    query = query.Where(device => device.CommunicationModuleCode == moduleCode);
                }
                var now = NodaTime.SystemClock.Instance.GetCurrentInstant();
                if (recentlySeen is bool requestedRecentlySeen)
                {
                    var cutoff = now - NodaTime.Duration.FromMinutes(effectiveRecentWithinMinutes!.Value);
                    query = requestedRecentlySeen
                        ? query.Where(device => device.LastSeenAt != null && device.LastSeenAt >= cutoff)
                        : query.Where(device => device.LastSeenAt == null || device.LastSeenAt < cutoff);
                }
                if (operatingUnitId is long requestedUnit)
                {
                    if (!ApiAccessContext.CanAccessOperatingUnit(scope, requestedUnit)) return Results.Forbid();
                    query = query.Where(device => device.OperatingUnitId == requestedUnit);
                }
                var total = await query.CountAsync(ct);
                IOrderedQueryable<Device> ordered = (sort, direction) switch
                {
                    ("status", "asc") => query.OrderBy(device => device.Status).ThenBy(device => device.SerialNumber),
                    ("status", "desc") => query.OrderByDescending(device => device.Status).ThenBy(device => device.SerialNumber),
                    ("lastSeenAt", "asc") => query.OrderBy(device => device.LastSeenAt).ThenBy(device => device.SerialNumber),
                    ("lastSeenAt", "desc") => query.OrderByDescending(device => device.LastSeenAt).ThenBy(device => device.SerialNumber),
                    (_, "desc") => query.OrderByDescending(device => device.SerialNumber),
                    _ => query.OrderBy(device => device.SerialNumber)
                };
                var devices = await ordered.Include(device => device.DeviceModel)
                    .ThenInclude(model => model.Capabilities)
                    .Include(device => device.OperatingUnit)
                    .Include(device => device.Subscription).ThenInclude(subscription => subscription!.Subscriber)
                    .Include(device => device.AlarmSnapshot)
                    .Skip(skip).Take(take)
                    .ToListAsync(ct);
                return Results.Ok(new MeterPage(devices.Select(device => ToResponse(device,
                    effectiveRecentWithinMinutes, now)).ToArray(), total, take, skip));
            });

            api.MapGet("/meters/{serialNumber}", async (HttpContext http, string serialNumber,
                WaterMeterDbContext db, CancellationToken ct) =>
            {
                var device = await ApiAccessContext.WithinScope(db.Devices.AsNoTracking(), ApiAccessContext.Get(http))
                    .Include(item => item.DeviceModel).ThenInclude(model => model.Capabilities)
                    .Include(item => item.OperatingUnit)
                    .Include(item => item.Subscription).ThenInclude(subscription => subscription!.Subscriber)
                    .Include(item => item.AlarmSnapshot)
                    .Where(device => device.SerialNumber == serialNumber)
                    .SingleOrDefaultAsync(ct);
                return device is null ? Results.NotFound(new { message = "کنتور با این سریال پیدا نشد." }) : Results.Ok(ToResponse(device));
            });

            api.MapPut("/meters/{serialNumber}", async (HttpContext http, string serialNumber,
                UpdateMeterRequest request, WaterMeterDbContext db, CancellationToken ct) =>
            {
                var scope = ApiAccessContext.Get(http);
                if (!scope.CanWrite && !scope.HasPermission("meters.manage")) return Results.StatusCode(StatusCodes.Status403Forbidden);
                var meter = await ApiAccessContext.WithinScope(db.Devices, scope)
                    .Include(item => item.DeviceModel).ThenInclude(model => model.Capabilities)
                    .SingleOrDefaultAsync(item => item.SerialNumber == serialNumber, ct);
                if (meter is null) return Results.NotFound(new { message = "کنتور با این سریال پیدا نشد." });
                if (!Enum.IsDefined(typeof(DeviceStatus), request.Status))
                    return Results.BadRequest(new { message = "وضعیت کنتور معتبر نیست." });

                string modelCode = string.IsNullOrWhiteSpace(request.ModelCode) ? string.Empty : request.ModelCode.Trim();
                var model = await db.DeviceModels.Include(item => item.Capabilities)
                    .SingleOrDefaultAsync(item => item.Code == modelCode && item.IsActive &&
                        item.IsProtocolSupported && item.TechnologyCode == "electromagnetic", ct);
                if (model is null) return Results.BadRequest(new { message = "مدل فعال الکترومغناطیسی پیدا نشد." });
                var moduleCode = NormalizeModuleCode(request.CommunicationModuleCode);
                var iccid = NormalizeIccid(request.CommunicationIccid);
                if (!TryValidateCommunication(moduleCode, iccid, out var communicationError))
                    return Results.BadRequest(new { message = communicationError });

                meter.DeviceModelId = model.Id;
                meter.DeviceModel = model;
                meter.Status = request.Status;
                meter.CommunicationModuleCode = moduleCode;
                meter.CommunicationIccid = iccid;
                await db.SaveChangesAsync(ct);
                await ApiAccessContext.AuditSensitiveOperationAsync(db, http, "meter.update", serialNumber,
                    new { meter.DeviceModelId, meter.Status, meter.CommunicationModuleCode }, ct);
                return Results.Ok(ToResponse(meter));
            });

            api.MapPut("/meters/{serialNumber}/assignment", async (HttpContext http, string serialNumber,
                MeterAssignmentRequest request, WaterMeterDbContext db, CancellationToken ct) =>
            {
                var scope = ApiAccessContext.Get(http);
                if (!scope.CanWrite && !scope.HasPermission("meters.manage")) return Results.StatusCode(StatusCodes.Status403Forbidden);
                var meter = await ApiAccessContext.WithinScope(db.Devices, scope)
                    .Include(item => item.DeviceModel).ThenInclude(model => model.Capabilities)
                    .SingleOrDefaultAsync(device => device.SerialNumber == serialNumber, ct);
                if (meter is null) return Results.NotFound(new { message = "کنتور با این سریال پیدا نشد." });
                OperatingUnit? targetUnit = null;
                if (request.OperatingUnitId is long unitId)
                {
                    targetUnit = await ApiAccessContext.WithinScope(db.OperatingUnits.AsNoTracking(), scope)
                        .SingleOrDefaultAsync(unit => unit.Id == unitId, ct);
                    if (targetUnit is null)
                        return Results.NotFound(new { message = "واحد بهره‌برداری در محدودهٔ دسترسی نیست." });
                }
                Subscription? targetSubscription = null;
                if (request.SubscriptionId is long subscriptionId)
                {
                    targetSubscription = await ApiAccessContext.WithinScope(db.Subscriptions.AsNoTracking(), scope)
                        .Include(item => item.Subscriber)
                        .SingleOrDefaultAsync(item => item.Id == subscriptionId && item.IsActive && !item.IsArchived, ct);
                    if (targetSubscription is null) return Results.NotFound(new { message = "اشتراک فعال در محدودهٔ دسترسی نیست." });
                }
                long? targetUnitId = request.OperatingUnitId ?? targetSubscription?.OperatingUnitId;
                if (request.OperatingUnitId is not null && targetSubscription?.OperatingUnitId is long subscriptionUnitId &&
                    request.OperatingUnitId != subscriptionUnitId)
                    return Results.BadRequest(new { message = "واحد کنتور و اشتراک باید یکسان باشد." });
                if (targetUnit is null && targetUnitId is long inferredUnitId)
                {
                    targetUnit = await ApiAccessContext.WithinScope(db.OperatingUnits.AsNoTracking(), scope)
                        .SingleOrDefaultAsync(unit => unit.Id == inferredUnitId, ct);
                    if (targetUnit is null)
                        return Results.NotFound(new { message = "واحد اشتراک در محدودهٔ دسترسی نیست." });
                }
                if (scope.ActiveOperatingUnitId is long activeUnitId && targetUnitId != activeUnitId ||
                    scope.AllowedOperatingUnitIds is { } allowedUnits &&
                    (targetUnitId is not long scopedUnitId || !allowedUnits.Contains(scopedUnitId)))
                    return Results.Forbid();
                if (targetSubscription is not null && targetUnitId != targetSubscription.OperatingUnitId)
                    return Results.BadRequest(new { message = "اشتراک و کنتور باید به یک واحد بهره‌برداری تعلق داشته باشند." });
                if (targetUnit is not null && targetSubscription is not null &&
                    targetUnit.TenantId != targetSubscription.TenantId)
                    return Results.BadRequest(new { message = "واحد و اشتراک باید متعلق به یک Tenant باشند." });
                long? targetTenantId = targetSubscription?.TenantId ?? targetUnit?.TenantId;
                if (targetTenantId is long resolvedTenantId)
                    meter.TenantId = resolvedTenantId;
                meter.OperatingUnitId = targetUnitId;
                meter.OperatingUnit = targetUnit;
                meter.SubscriptionId = request.SubscriptionId;
                meter.Subscription = targetSubscription;
                if ((request.InstallationLatitude is null) != (request.InstallationLongitude is null))
                    return Results.BadRequest(new { message = "عرض و طول جغرافیایی باید هم‌زمان ارسال شوند." });
                if (request.InstallationAddress?.Length > 500)
                    return Results.BadRequest(new { message = "نشانی نصب حداکثر ۵۰۰ نویسه باشد." });
                if (request.InstallationLatitude is double latitude && !double.IsFinite(latitude) ||
                    request.InstallationLongitude is double longitude && !double.IsFinite(longitude))
                    return Results.BadRequest(new { message = "مختصات نصب باید عدد معتبر باشند." });
                meter.InstallationLatitude = request.InstallationLatitude;
                meter.InstallationLongitude = request.InstallationLongitude;
                meter.InstallationAddress = string.IsNullOrWhiteSpace(request.InstallationAddress) ? null : request.InstallationAddress.Trim();
                if (meter.InstallationLatitude is < -90 or > 90 || meter.InstallationLongitude is < -180 or > 180)
                    return Results.BadRequest(new { message = "مختصات نصب معتبر نیستند." });
                if (targetUnit?.BoundaryGeoJson is { Length: > 0 } boundary)
                {
                    if (meter.InstallationLatitude is not double latitudeValue ||
                        meter.InstallationLongitude is not double longitudeValue ||
                        !GeoJsonPolygonGeometry.ContainsPoint(boundary, longitudeValue, latitudeValue))
                        return Results.BadRequest(new
                        {
                            message = "نقطهٔ نصب باید داخل محدودهٔ جغرافیایی واحد بهره‌برداری باشد."
                        });
                }
                await db.SaveChangesAsync(ct);
                await ApiAccessContext.AuditSensitiveOperationAsync(db, http, "meter.assignment.update", serialNumber,
                    new { meter.TenantId, meter.SubscriptionId, meter.OperatingUnitId }, ct);
                return Results.Ok(ToResponse(meter));
            });
        }
        return endpoints;
    }

    private const string DefaultDeviceModelCode = "electromagnetic-generic-v03";
    private static readonly CommunicationModuleResponse[] CommunicationModules =
    [
        new("2g", "2G", true),
        new("4g", "4G", true),
        new("nb-iot", "NB-IoT", true)
    ];

    private static string? NormalizeModuleCode(string? value) =>
        string.IsNullOrWhiteSpace(value) ? null : value.Trim().ToLowerInvariant();

    private static string? NormalizeIccid(string? value) =>
        string.IsNullOrWhiteSpace(value) ? null : value.Trim();

    private static bool TryValidateCommunication(string? moduleCode, string? iccid, out string error)
    {
        if (moduleCode is not null && !CommunicationModules.Any(module => module.Code == moduleCode))
        {
            error = "نوع ماژول ارتباطی پشتیبانی نمی‌شود.";
            return false;
        }
        if (moduleCode is not null && CommunicationModules.Single(module => module.Code == moduleCode).RequiresSimIccid &&
            (iccid is null || iccid.Length > 32 || !iccid.All(char.IsAsciiDigit)))
        {
            error = "برای این ماژول، ICCID عددی حداکثر ۳۲ رقمی الزامی است.";
            return false;
        }
        if (iccid is { Length: > 32 } || iccid is not null && !iccid.All(char.IsAsciiDigit))
        {
            error = "ICCID باید فقط شامل رقم و حداکثر ۳۲ نویسه باشد.";
            return false;
        }
        error = string.Empty;
        return true;
    }

    private static MeterResponse ToResponse(Device device, int? recentWithinMinutes = null,
        NodaTime.Instant? evaluatedAt = null) => new(device.Id, device.SerialNumber,
        device.Status, device.LastSeenAt is NodaTime.Instant seenAt ? InstantPattern.ExtendedIso.Format(seenAt) : null,
        device.HasPendingCommands, device.TenantId,
        device.OperatingUnitId, device.SubscriptionId,
        device.Subscription?.SubscriberId, device.Subscription?.Subscriber?.Name,
        device.Subscription?.AccountNumber, device.OperatingUnit?.Name,
        recentWithinMinutes is int threshold
            ? device.LastSeenAt is NodaTime.Instant lastSeen &&
              lastSeen >= (evaluatedAt ?? NodaTime.SystemClock.Instance.GetCurrentInstant()) - NodaTime.Duration.FromMinutes(threshold)
            : null,
        device.LastPositiveCumulative, device.LastReverseCumulative, device.LastInstantaneousFlow,
        device.LastSignalStrength, ToActiveAlarmCodes(device.AlarmSnapshot),
        device.InstallationLatitude,
        device.InstallationLongitude, device.InstallationAddress,
        device.CommunicationModuleCode, device.CommunicationIccid,
        new DeviceModelResponse(device.DeviceModel.Code, device.DeviceModel.Name,
            device.DeviceModel.TechnologyCode, device.DeviceModel.ProtocolProfileCode,
            device.DeviceModel.IsProtocolSupported,
            device.DeviceModel.Capabilities.Select(capability => capability.Code).OrderBy(code => code).ToArray()));

    private static string[] ToActiveAlarmCodes(DeviceAlarmSnapshot? snapshot)
    {
        if (snapshot is null) return [];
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
        return alarms.ToArray();
    }

    private static bool TryValidateSerial(string? value, out string serial)
    {
        serial = value?.Trim() ?? string.Empty;
        return serial.Length is >= 1 and <= 34 && serial.All(char.IsAsciiDigit);
    }

    public sealed record CreateMeterRequest(string? SerialNumber, string? TenantCode,
        long? OperatingUnitId, string? ModelCode = null, string? CommunicationModuleCode = null,
        string? CommunicationIccid = null);
    public sealed record UpdateMeterRequest(string ModelCode, short Status,
        string? CommunicationModuleCode, string? CommunicationIccid);
    public sealed record CommunicationModuleResponse(string Code, string Name, bool RequiresSimIccid);
    public sealed record MeterAssignmentRequest(long? SubscriptionId, long? OperatingUnitId,
        double? InstallationLatitude, double? InstallationLongitude, string? InstallationAddress);
    public sealed record MeterPage(IReadOnlyList<MeterResponse> Items, int Total, int Limit, int Offset);
    public sealed record MeterResponse(long Id, string SerialNumber, short Status,
        string? LastSeenAt, bool HasPendingCommands, long? TenantId,
        long? OperatingUnitId, long? SubscriptionId, long? SubscriberId, string? SubscriberName,
        string? AccountNumber, string? OperatingUnitName, bool? RecentlySeen,
        double? PositiveCumulative, double? ReverseCumulative, double? InstantaneousFlow,
        int? SignalStrength, string[] ActiveAlarmCodes, double? InstallationLatitude,
        double? InstallationLongitude, string? InstallationAddress,
        string? CommunicationModuleCode, string? CommunicationIccid, DeviceModelResponse Model);
    public sealed record DeviceModelResponse(string Code, string Name, string TechnologyCode,
        string ProtocolProfileCode, bool IsProtocolSupported, string[] Capabilities);
}
