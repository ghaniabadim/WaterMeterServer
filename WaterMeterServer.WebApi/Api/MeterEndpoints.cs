using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Microsoft.EntityFrameworkCore;
using WaterMeterServer.Domain.Models;
using WaterMeterServer.Domain.Entities;
using WaterMeterServer.Infrastructure.Persistence;
using NodaTime.Text;

namespace WaterMeterServer.WebApi;

public static class MeterEndpoints
{
    public static IEndpointRouteBuilder MapMeterEndpoints(this IEndpointRouteBuilder endpoints)
    {
        foreach (var api in new[] { endpoints.MapGroup("/api"), endpoints.MapGroup("/api/v1"), endpoints.MapGroup("/api/v2") })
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

            api.MapGet("/meters/summary", async (HttpContext http, WaterMeterDbContext db,
                IConfiguration configuration, CancellationToken ct) =>
            {
                var scope = ApiAccessContext.Get(http);
                int? threshold = configuration.GetValue<int?>("Dashboard:RecentlySeenWithinMinutes");
                if (threshold is < 1 or > 10080 || threshold is null)
                    return Results.BadRequest(new
                    {
                        message = "تنظیم Dashboard:RecentlySeenWithinMinutes باید بین ۱ تا ۱۰۰۸۰ باشد."
                    });

                var now = NodaTime.SystemClock.Instance.GetCurrentInstant();
                var cutoff = now - NodaTime.Duration.FromMinutes(threshold.Value);
                var meters = ApiAccessContext.WithinScope(db.Devices.AsNoTracking(), scope);
                var counts = await meters.GroupBy(_ => 1)
                    .Select(group => new
                    {
                        Total = group.Count(),
                        StableConnection = group.Count(device => device.LastSeenAt != null && device.LastSeenAt >= cutoff),
                        UnstableConnection = group.Count(device => device.LastSeenAt != null && device.LastSeenAt < cutoff),
                        UnknownConnection = group.Count(device => device.LastSeenAt == null),
                        WithAlerts = group.Count(device => device.AlarmSnapshot != null &&
                            (device.AlarmSnapshot.PumpOff || device.AlarmSnapshot.MeterRemoved ||
                             device.AlarmSnapshot.MagneticInterference || device.AlarmSnapshot.RelayFault ||
                             device.AlarmSnapshot.EmptyPipe || device.AlarmSnapshot.ExcitationAlarm ||
                             device.AlarmSnapshot.LowSignal || device.AlarmSnapshot.MeasurementError ||
                             device.AlarmSnapshot.Backflow || device.AlarmSnapshot.AbnormallyHighFlow ||
                             device.AlarmSnapshot.StorageError || device.AlarmSnapshot.TrafficCollectionError ||
                             device.AlarmSnapshot.LowBattery || device.AlarmSnapshot.PowerLockout))
                    })
                    .SingleOrDefaultAsync(ct);

                http.Response.Headers.CacheControl = "no-store";
                return Results.Ok(new MeterSummaryResponse(
                    counts?.Total ?? 0, counts?.StableConnection ?? 0,
                    counts?.UnstableConnection ?? 0, counts?.UnknownConnection ?? 0,
                    counts?.WithAlerts ?? 0, threshold.Value));
            });

            api.MapPost("/meters", async (HttpContext http, CreateMeterRequest request,
                WaterMeterDbContext db, CancellationToken ct) =>
            {
                var scope = ApiAccessContext.Get(http);
                if (!scope.CanWrite && !scope.HasPermission("meters.manage")) return Results.StatusCode(StatusCodes.Status403Forbidden);
                if (!TryValidateSerial(request.SerialNumber, out var serial))
                    return Results.BadRequest(new { message = "شمارهٔ سریال باید دقیقاً ۱۲ رقم باشد." });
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
                if (!TryValidateMeterManagementFields(request.SimPhoneNumber, request.SimOperator,
                        request.MaximumAllowedFlowRate, out var simPhone, out var operatorName, out var fieldError))
                    return Results.BadRequest(new { message = fieldError });

                OperatingUnit? unit = null;
                if (request.OperatingUnitId is long unitId)
                {
                    unit = await ApiAccessContext.WithinScope(db.OperatingUnits.AsNoTracking(), scope)
                        .SingleOrDefaultAsync(item => item.Id == unitId && item.TenantId == tenant.Id, ct);
                    if (unit is null)
                        return Results.NotFound(new { message = "واحد بهره‌برداری در محدودهٔ دسترسی نیست." });
                }
                if (scope.ActiveOperatingUnitId is not null &&
                        (unit is null || !ApiAccessContext.CanAccessOperatingUnit(scope, unit.Id)) ||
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
                    CommunicationIccid = NormalizeIccid(request.CommunicationIccid),
                    SimPhoneNumber = simPhone,
                    SimOperator = operatorName,
                    MaximumAllowedFlowRate = request.MaximumAllowedFlowRate
                };
                if (!TryValidateCommunication(device.CommunicationModuleCode, device.CommunicationIccid,
                        device.SimPhoneNumber, out var communicationError))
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
                await ApiAccessContext.AuditSensitiveOperationAsync(http, "meter.create", serial,
                    new { device.Id, device.TenantId, device.OperatingUnitId }, ct);
                return Results.Created(ApiResourceLocation.For(http, $"meters/{Uri.EscapeDataString(serial)}"),
                    ToResponse(device));
            });

            api.MapGet("/meters", async (HttpContext http, WaterMeterDbContext db,
                IConfiguration configuration,
                string? search, short? status, long? operatingUnitId, long? subscriberId,
                string? communicationModuleCode, bool? recentlySeen,
                string[]? connectionStatuses,
                string? modelCode, string? simOperator, string? lastReadingFrom, string? lastReadingTo,
                int? minimumAlertCount, int? maximumAlertCount, bool? hasAlert, bool? archived, string? archiveState,
                string? sortBy, string? sortDirection, int? limit, int? offset,
                short[]? statuses, long[]? operatingUnitIds, long[]? subscriberIds,
                string[]? communicationModuleCodes, string[]? modelCodes, string[]? simOperators,
                CancellationToken ct) =>
            {
                var scope = ApiAccessContext.Get(http);
                int take = limit ?? 100;
                int skip = offset ?? 0;
                if (take is < 1 or > 200 || skip < 0)
                    return Results.BadRequest(new { message = "limit باید ۱ تا ۲۰۰ و offset غیرمنفی باشد." });
                if (statuses is { Length: > 50 } || operatingUnitIds is { Length: > 50 } ||
                    subscriberIds is { Length: > 50 } || communicationModuleCodes is { Length: > 50 } ||
                    modelCodes is { Length: > 50 } || simOperators is { Length: > 50 } ||
                    statuses?.Any(value => !Enum.IsDefined(typeof(DeviceStatus), value)) == true ||
                    operatingUnitIds?.Any(value => value < 1) == true || subscriberIds?.Any(value => value < 1) == true ||
                    communicationModuleCodes?.Any(string.IsNullOrWhiteSpace) == true ||
                    modelCodes?.Any(value => string.IsNullOrWhiteSpace(value) || value.Length > 64) == true ||
                    connectionStatuses is { Length: > 3 } ||
                    connectionStatuses?.Any(value => value is not ("stable" or "unstable" or "unknown")) == true ||
                    simOperators?.Any(value => string.IsNullOrWhiteSpace(value) || value.Length > 64) == true)
                    return Results.BadRequest(new { message = "فیلتر چندانتخابی کنتورها نامعتبر است." });
                int? effectiveRecentWithinMinutes = configuration.GetValue<int?>("Dashboard:RecentlySeenWithinMinutes");
                if (effectiveRecentWithinMinutes is < 1 or > 10080 ||
                    recentlySeen is not null && effectiveRecentWithinMinutes is null)
                    return Results.BadRequest(new { message = "تنظیم Dashboard:RecentlySeenWithinMinutes باید بین ۱ تا ۱۰۰۸۰ باشد." });
                bool wantsStable = connectionStatuses?.Contains("stable", StringComparer.Ordinal) == true;
                bool wantsUnstable = connectionStatuses?.Contains("unstable", StringComparer.Ordinal) == true;
                bool wantsUnknown = connectionStatuses?.Contains("unknown", StringComparer.Ordinal) == true;
                if ((wantsStable || wantsUnstable) && effectiveRecentWithinMinutes is null)
                    return Results.BadRequest(new { message = "تنظیم Dashboard:RecentlySeenWithinMinutes برای فیلتر اتصال الزامی است." });
                string sort = string.IsNullOrWhiteSpace(sortBy) ? "serialnumber" : sortBy.Trim().ToLowerInvariant();
                string direction = string.IsNullOrWhiteSpace(sortDirection) ? "asc" : sortDirection.Trim().ToLowerInvariant();
                string archiveFilter = string.IsNullOrWhiteSpace(archiveState)
                    ? archived == true ? "archived" : "active"
                    : archiveState.Trim().ToLowerInvariant();
                if (sort is not ("serialnumber" or "status" or "lastseenat" or "readingat" or "modelcode" or "metertype" or
                        "simoperator" or "simnumber" or "customer" or "subscriber" or "subscription" or "region" or "operatingunit" or
                        "consumption" or "positivecumulative" or "alertcount") ||
                    direction is not ("asc" or "desc") || archiveFilter is not ("active" or "archived" or "all"))
                    return Results.BadRequest(new { message = "sortBy یا sortDirection معتبر نیست." });
                bool includeArchived = archiveFilter is "archived" or "all";
                if (includeArchived && !scope.IsSystemAdministrator) return Results.Forbid();
                // WithinScope intentionally excludes archived devices for normal reads. Archived
                // views are restricted to the system administrator above, so use the tenant-wide
                // device set only for those explicitly authorized archive states.
                var query = includeArchived && scope.IsSystemAdministrator
                    ? db.Devices.AsNoTracking()
                    : ApiAccessContext.WithinScope(db.Devices.AsNoTracking(), scope);
                if (archiveFilter != "all")
                    query = query.Where(device => device.IsArchived == (archiveFilter == "archived"));
                if (!string.IsNullOrWhiteSpace(search))
                {
                    var value = search.Trim();
                    if (value.Length > 100) return Results.BadRequest(new { message = "search حداکثر ۱۰۰ نویسه باشد." });
                    query = query.Where(device => EF.Functions.ILike(device.SerialNumber, $"%{value}%") ||
                        device.Subscription != null &&
                        (EF.Functions.ILike(device.Subscription.AccountNumber, $"%{value}%") ||
                         EF.Functions.ILike(device.Subscription.Subscriber.Name, $"%{value}%")) ||
                        device.SimPhoneNumber != null && EF.Functions.ILike(device.SimPhoneNumber, $"%{value}%") ||
                        device.SimOperator != null && EF.Functions.ILike(device.SimOperator, $"%{value}%") ||
                        EF.Functions.ILike(device.DeviceModel.Name, $"%{value}%") ||
                        device.OperatingUnit != null && EF.Functions.ILike(device.OperatingUnit.Name, $"%{value}%"));
                }
                if (status is short requestedStatus) query = query.Where(device => device.Status == requestedStatus);
                if (statuses is { Length: > 0 })
                    query = query.Where(device => statuses.Contains(device.Status));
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
                if (communicationModuleCodes is { Length: > 0 })
                {
                    string[] selectedModules = communicationModuleCodes.Select(value => NormalizeModuleCode(value)!)
                        .Distinct(StringComparer.Ordinal).ToArray();
                    if (selectedModules.Any(code => !CommunicationModules.Any(module => module.Code == code)))
                        return Results.BadRequest(new { message = "فهرست ماژول‌های ارتباطی پشتیبانی نمی‌شود." });
                    query = query.Where(device => device.CommunicationModuleCode != null &&
                        selectedModules.Contains(device.CommunicationModuleCode));
                }
                if (!string.IsNullOrWhiteSpace(modelCode))
                {
                    string requestedModel = modelCode.Trim();
                    if (requestedModel.Length > 64)
                        return Results.BadRequest(new { message = "modelCode حداکثر ۶۴ نویسه باشد." });
                    query = query.Where(device => device.DeviceModel.Code == requestedModel);
                }
                if (modelCodes is { Length: > 0 })
                {
                    string[] selectedModels = modelCodes.Select(value => value.Trim()).Distinct(StringComparer.Ordinal).ToArray();
                    query = query.Where(device => selectedModels.Contains(device.DeviceModel.Code));
                }
                if (!string.IsNullOrWhiteSpace(simOperator))
                {
                    string requestedOperator = simOperator.Trim();
                    if (requestedOperator.Length > 64)
                        return Results.BadRequest(new { message = "simOperator حداکثر ۶۴ نویسه باشد." });
                    query = query.Where(device => device.SimOperator == requestedOperator);
                }
                if (simOperators is { Length: > 0 })
                {
                    string[] selectedOperators = simOperators.Select(value => value.Trim())
                        .Distinct(StringComparer.Ordinal).ToArray();
                    query = query.Where(device => device.SimOperator != null && selectedOperators.Contains(device.SimOperator));
                }
                if (minimumAlertCount is < 0 or > 14 || maximumAlertCount is < 0 or > 14 ||
                    minimumAlertCount is int minCount && maximumAlertCount is int maxCount && minCount > maxCount)
                    return Results.BadRequest(new { message = "محدودهٔ alertCount باید ۰ تا ۱۴ و minimum حداکثر maximum باشد." });
                if (!TryParseOptionalInstant(lastReadingFrom, out var readingFrom) ||
                    !TryParseOptionalInstant(lastReadingTo, out var readingTo) ||
                    readingFrom is not null && readingTo is not null && readingFrom >= readingTo)
                    return Results.BadRequest(new { message = "بازهٔ آخرین قرائت باید ISO 8601 معتبر و from پیش از to باشد." });
                if (readingFrom is NodaTime.Instant fromInstant)
                    query = query.Where(device => db.TelemetryRecords.Any(reading =>
                        reading.DeviceId == device.Id && reading.RecordedAt >= fromInstant));
                if (readingTo is NodaTime.Instant toInstant)
                    query = query.Where(device => db.TelemetryRecords.Any(reading => reading.DeviceId == device.Id) &&
                        !db.TelemetryRecords.Any(reading => reading.DeviceId == device.Id &&
                            reading.RecordedAt >= toInstant));
                if (minimumAlertCount is int minimum && minimum > 0)
                    query = query.Where(device => db.DeviceAlarmSnapshots.Any(alarm => alarm.DeviceId == device.Id &&
                        ((alarm.PumpOff ? 1 : 0) + (alarm.MeterRemoved ? 1 : 0) +
                         (alarm.MagneticInterference ? 1 : 0) + (alarm.RelayFault ? 1 : 0) +
                         (alarm.EmptyPipe ? 1 : 0) + (alarm.ExcitationAlarm ? 1 : 0) +
                         (alarm.LowSignal ? 1 : 0) + (alarm.MeasurementError ? 1 : 0) +
                         (alarm.Backflow ? 1 : 0) + (alarm.AbnormallyHighFlow ? 1 : 0) +
                         (alarm.StorageError ? 1 : 0) + (alarm.TrafficCollectionError ? 1 : 0) +
                         (alarm.LowBattery ? 1 : 0) + (alarm.PowerLockout ? 1 : 0)) >= minimum));
                if (maximumAlertCount is int maximum)
                    query = query.Where(device => !db.DeviceAlarmSnapshots.Any(alarm => alarm.DeviceId == device.Id &&
                        ((alarm.PumpOff ? 1 : 0) + (alarm.MeterRemoved ? 1 : 0) +
                         (alarm.MagneticInterference ? 1 : 0) + (alarm.RelayFault ? 1 : 0) +
                         (alarm.EmptyPipe ? 1 : 0) + (alarm.ExcitationAlarm ? 1 : 0) +
                         (alarm.LowSignal ? 1 : 0) + (alarm.MeasurementError ? 1 : 0) +
                         (alarm.Backflow ? 1 : 0) + (alarm.AbnormallyHighFlow ? 1 : 0) +
                         (alarm.StorageError ? 1 : 0) + (alarm.TrafficCollectionError ? 1 : 0) +
                         (alarm.LowBattery ? 1 : 0) + (alarm.PowerLockout ? 1 : 0)) > maximum));
                if (hasAlert is bool hasActiveAlert)
                {
                    var devicesWithAlerts = db.DeviceAlarmSnapshots.AsNoTracking().Where(alarm =>
                        (alarm.PumpOff ? 1 : 0) + (alarm.MeterRemoved ? 1 : 0) +
                        (alarm.MagneticInterference ? 1 : 0) + (alarm.RelayFault ? 1 : 0) +
                        (alarm.EmptyPipe ? 1 : 0) + (alarm.ExcitationAlarm ? 1 : 0) +
                        (alarm.LowSignal ? 1 : 0) + (alarm.MeasurementError ? 1 : 0) +
                        (alarm.Backflow ? 1 : 0) + (alarm.AbnormallyHighFlow ? 1 : 0) +
                        (alarm.StorageError ? 1 : 0) + (alarm.TrafficCollectionError ? 1 : 0) +
                        (alarm.LowBattery ? 1 : 0) + (alarm.PowerLockout ? 1 : 0) > 0);
                    query = hasActiveAlert
                        ? query.Where(device => devicesWithAlerts.Any(alarm => alarm.DeviceId == device.Id))
                        : query.Where(device => !devicesWithAlerts.Any(alarm => alarm.DeviceId == device.Id));
                }
                var now = NodaTime.SystemClock.Instance.GetCurrentInstant();
                if (recentlySeen is bool requestedRecentlySeen)
                {
                    var cutoff = now - NodaTime.Duration.FromMinutes(effectiveRecentWithinMinutes!.Value);
                    query = requestedRecentlySeen
                        ? query.Where(device => device.LastSeenAt != null && device.LastSeenAt >= cutoff)
                        : query.Where(device => device.LastSeenAt == null || device.LastSeenAt < cutoff);
                }
                if (connectionStatuses is { Length: > 0 })
                {
                    var cutoff = effectiveRecentWithinMinutes is int threshold
                        ? now - NodaTime.Duration.FromMinutes(threshold)
                        : NodaTime.Instant.MinValue;
                    query = query.Where(device =>
                        wantsStable && device.LastSeenAt != null && device.LastSeenAt >= cutoff ||
                        wantsUnstable && device.LastSeenAt != null && device.LastSeenAt < cutoff ||
                        wantsUnknown && (!effectiveRecentWithinMinutes.HasValue || device.LastSeenAt == null));
                }
                if (operatingUnitId is long requestedUnit)
                {
                    if (!ApiAccessContext.CanAccessOperatingUnit(scope, requestedUnit)) return Results.Forbid();
                    query = query.Where(device => device.OperatingUnitId == requestedUnit);
                }
                if (operatingUnitIds is { Length: > 0 })
                {
                    if (operatingUnitIds.Any(id => !ApiAccessContext.CanAccessOperatingUnit(scope, id)))
                        return Results.StatusCode(StatusCodes.Status403Forbidden);
                    query = query.Where(device => device.OperatingUnitId.HasValue &&
                        operatingUnitIds.Contains(device.OperatingUnitId.Value));
                }
                if (subscriberIds is { Length: > 0 })
                    query = query.Where(device => device.Subscription != null &&
                        subscriberIds.Contains(device.Subscription.SubscriberId));
                var total = await query.CountAsync(ct);
                IOrderedQueryable<Device> ordered = (sort, direction) switch
                {
                    ("modelcode" or "metertype", "asc") => query.OrderBy(device => device.DeviceModel.Code).ThenBy(device => device.SerialNumber),
                    ("modelcode" or "metertype", "desc") => query.OrderByDescending(device => device.DeviceModel.Code).ThenBy(device => device.SerialNumber),
                    ("simoperator", "asc") => query.OrderBy(device => device.SimOperator).ThenBy(device => device.SerialNumber),
                    ("simoperator", "desc") => query.OrderByDescending(device => device.SimOperator).ThenBy(device => device.SerialNumber),
                    ("simnumber", "asc") => query.OrderBy(device => device.SimPhoneNumber).ThenBy(device => device.SerialNumber),
                    ("simnumber", "desc") => query.OrderByDescending(device => device.SimPhoneNumber).ThenBy(device => device.SerialNumber),
                    ("customer" or "subscriber", "asc") => query.OrderBy(device => device.Subscription!.Subscriber.Name).ThenBy(device => device.SerialNumber),
                    ("customer" or "subscriber", "desc") => query.OrderByDescending(device => device.Subscription!.Subscriber.Name).ThenBy(device => device.SerialNumber),
                    ("subscription", "asc") => query.OrderBy(device => device.Subscription!.AccountNumber).ThenBy(device => device.SerialNumber),
                    ("subscription", "desc") => query.OrderByDescending(device => device.Subscription!.AccountNumber).ThenBy(device => device.SerialNumber),
                    ("region" or "operatingunit", "asc") => query.OrderBy(device => device.OperatingUnit!.Name).ThenBy(device => device.SerialNumber),
                    ("region" or "operatingunit", "desc") => query.OrderByDescending(device => device.OperatingUnit!.Name).ThenBy(device => device.SerialNumber),
                    ("consumption" or "positivecumulative", "asc") => query.OrderBy(device => device.LastPositiveCumulative).ThenBy(device => device.SerialNumber),
                    ("consumption" or "positivecumulative", "desc") => query.OrderByDescending(device => device.LastPositiveCumulative).ThenBy(device => device.SerialNumber),
                    ("alertcount", "asc") => query.OrderBy(device => db.DeviceAlarmSnapshots.Where(alarm => alarm.DeviceId == device.Id)
                        .Select(alarm => (alarm.PumpOff ? 1 : 0) + (alarm.MeterRemoved ? 1 : 0) +
                            (alarm.MagneticInterference ? 1 : 0) + (alarm.RelayFault ? 1 : 0) +
                            (alarm.EmptyPipe ? 1 : 0) + (alarm.ExcitationAlarm ? 1 : 0) +
                            (alarm.LowSignal ? 1 : 0) + (alarm.MeasurementError ? 1 : 0) +
                            (alarm.Backflow ? 1 : 0) + (alarm.AbnormallyHighFlow ? 1 : 0) +
                            (alarm.StorageError ? 1 : 0) + (alarm.TrafficCollectionError ? 1 : 0) +
                            (alarm.LowBattery ? 1 : 0) + (alarm.PowerLockout ? 1 : 0)).FirstOrDefault()).ThenBy(device => device.SerialNumber),
                    ("alertcount", "desc") => query.OrderByDescending(device => db.DeviceAlarmSnapshots.Where(alarm => alarm.DeviceId == device.Id)
                        .Select(alarm => (alarm.PumpOff ? 1 : 0) + (alarm.MeterRemoved ? 1 : 0) +
                            (alarm.MagneticInterference ? 1 : 0) + (alarm.RelayFault ? 1 : 0) +
                            (alarm.EmptyPipe ? 1 : 0) + (alarm.ExcitationAlarm ? 1 : 0) +
                            (alarm.LowSignal ? 1 : 0) + (alarm.MeasurementError ? 1 : 0) +
                            (alarm.Backflow ? 1 : 0) + (alarm.AbnormallyHighFlow ? 1 : 0) +
                            (alarm.StorageError ? 1 : 0) + (alarm.TrafficCollectionError ? 1 : 0) +
                            (alarm.LowBattery ? 1 : 0) + (alarm.PowerLockout ? 1 : 0)).FirstOrDefault()).ThenBy(device => device.SerialNumber),
                    ("status", "asc") => query.OrderBy(device => device.Status).ThenBy(device => device.SerialNumber),
                    ("status", "desc") => query.OrderByDescending(device => device.Status).ThenBy(device => device.SerialNumber),
                    ("lastseenat" or "readingat", "asc") => query.OrderBy(device => device.LastSeenAt).ThenBy(device => device.SerialNumber),
                    ("lastseenat" or "readingat", "desc") => query.OrderByDescending(device => device.LastSeenAt).ThenBy(device => device.SerialNumber),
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
                WaterMeterDbContext db, IConfiguration configuration, CancellationToken ct) =>
            {
                int? effectiveRecentWithinMinutes = configuration.GetValue<int?>("Dashboard:RecentlySeenWithinMinutes");
                if (effectiveRecentWithinMinutes is < 1 or > 10080)
                    return Results.BadRequest(new { message = "تنظیم Dashboard:RecentlySeenWithinMinutes باید بین ۱ تا ۱۰۰۸۰ باشد." });
                var device = await ApiAccessContext.WithinScope(db.Devices.AsNoTracking(), ApiAccessContext.Get(http))
                    .Include(item => item.DeviceModel).ThenInclude(model => model.Capabilities)
                    .Include(item => item.OperatingUnit)
                    .Include(item => item.Subscription).ThenInclude(subscription => subscription!.Subscriber)
                    .Include(item => item.AlarmSnapshot)
                    .Where(device => device.SerialNumber == serialNumber)
                    .SingleOrDefaultAsync(ct);
                return device is null ? Results.NotFound(new { message = "کنتور با این سریال پیدا نشد." }) :
                    Results.Ok(ToResponse(device, effectiveRecentWithinMinutes,
                        NodaTime.SystemClock.Instance.GetCurrentInstant()));
            });

            api.MapPut("/meters/{serialNumber}", async (HttpContext http, string serialNumber,
                UpdateMeterRequest request, WaterMeterDbContext db, IConfiguration configuration, CancellationToken ct) =>
            {
                int? effectiveRecentWithinMinutes = configuration.GetValue<int?>("Dashboard:RecentlySeenWithinMinutes");
                if (effectiveRecentWithinMinutes is < 1 or > 10080)
                    return Results.BadRequest(new { message = "تنظیم Dashboard:RecentlySeenWithinMinutes باید ۱ تا ۱۰۰۸۰ باشد." });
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
                if (!TryValidateMeterManagementFields(request.SimPhoneNumber, request.SimOperator,
                        request.MaximumAllowedFlowRate, out var simPhone, out var operatorName, out var fieldError))
                    return Results.BadRequest(new { message = fieldError });
                if (!TryValidateCommunication(moduleCode, iccid, simPhone, out var communicationError))
                    return Results.BadRequest(new { message = communicationError });

                meter.DeviceModelId = model.Id;
                meter.DeviceModel = model;
                meter.Status = request.Status;
                meter.CommunicationModuleCode = moduleCode;
                meter.CommunicationIccid = iccid;
                meter.SimPhoneNumber = simPhone;
                meter.SimOperator = operatorName;
                meter.MaximumAllowedFlowRate = request.MaximumAllowedFlowRate;
                await db.SaveChangesAsync(ct);
                await ApiAccessContext.AuditSensitiveOperationAsync(http, "meter.update", serialNumber,
                    new { meter.DeviceModelId, meter.Status, meter.CommunicationModuleCode }, ct);
                return Results.Ok(ToResponse(meter, effectiveRecentWithinMinutes,
                    NodaTime.SystemClock.Instance.GetCurrentInstant()));
            });

            api.MapDelete("/meters/{serialNumber}", async (HttpContext http, string serialNumber,
                WaterMeterDbContext db, CancellationToken ct) =>
            {
                var scope = ApiAccessContext.Get(http);
                if (!scope.CanWrite && !scope.HasPermission("meters.manage")) return Results.Forbid();
                var meter = await ApiAccessContext.WithinScope(db.Devices, scope)
                    .SingleOrDefaultAsync(device => device.SerialNumber == serialNumber, ct);
                if (meter is null) return Results.NotFound();
                meter.IsArchived = true;
                await db.SaveChangesAsync(ct);
                await ApiAccessContext.AuditSensitiveOperationAsync(http, "meter.archive", serialNumber,
                    new { meter.Id, meter.TenantId }, ct);
                return Results.NoContent();
            });

            api.MapPost("/meters/{serialNumber}/restore", async (HttpContext http, string serialNumber,
                WaterMeterDbContext db, CancellationToken ct) =>
            {
                var scope = ApiAccessContext.Get(http);
                if (!scope.IsSystemAdministrator || !scope.HasPermission("meters.manage")) return Results.Forbid();
                var meter = await db.Devices.SingleOrDefaultAsync(device =>
                    device.SerialNumber == serialNumber && device.IsArchived, ct);
                if (meter is null) return Results.NotFound();
                meter.IsArchived = false;
                await db.SaveChangesAsync(ct);
                await ApiAccessContext.AuditSensitiveOperationAsync(http, "meter.restore", serialNumber,
                    new { meter.Id, meter.TenantId }, ct);
                return Results.NoContent();
            });

            api.MapPut("/meters/{serialNumber}/assignment", async (HttpContext http, string serialNumber,
                MeterAssignmentRequest request, WaterMeterDbContext db, IConfiguration configuration, CancellationToken ct) =>
            {
                int? effectiveRecentWithinMinutes = configuration.GetValue<int?>("Dashboard:RecentlySeenWithinMinutes");
                if (effectiveRecentWithinMinutes is < 1 or > 10080)
                    return Results.BadRequest(new { message = "تنظیم Dashboard:RecentlySeenWithinMinutes باید ۱ تا ۱۰۰۸۰ باشد." });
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
                if (scope.ActiveOperatingUnitId is not null &&
                        (targetUnitId is not long selectedUnitId ||
                         !ApiAccessContext.CanAccessOperatingUnit(scope, selectedUnitId)) ||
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
                await ApiAccessContext.AuditSensitiveOperationAsync(http, "meter.assignment.update", serialNumber,
                    new { meter.TenantId, meter.SubscriptionId, meter.OperatingUnitId }, ct);
                return Results.Ok(ToResponse(meter, effectiveRecentWithinMinutes,
                    NodaTime.SystemClock.Instance.GetCurrentInstant()));
            });
        }
        endpoints.MapPatch("/api/v2/meters/{serialNumber}", async (HttpContext http, string serialNumber,
            SetArchiveStateRequest request, WaterMeterDbContext db, CancellationToken ct) =>
        {
            if (request.IsArchived is null) return Results.BadRequest(new { message = "فیلد isArchived الزامی است." });
            if (request.IsArchived.Value) return Results.BadRequest(new { message = "برای آرشیو از DELETE استفاده کنید." });
            var scope = ApiAccessContext.Get(http);
            if (!scope.IsSystemAdministrator || !scope.HasPermission("meters.manage")) return Results.Forbid();
            var meter = await db.Devices.SingleOrDefaultAsync(device => device.SerialNumber == serialNumber && device.IsArchived, ct);
            if (meter is null) return Results.NotFound();
            meter.IsArchived = false;
            await db.SaveChangesAsync(ct);
            await ApiAccessContext.AuditSensitiveOperationAsync(http, "meter.restore", serialNumber, new { meter.Id, meter.TenantId }, ct);
            return Results.NoContent();
        });
        return endpoints;
    }

    private const string DefaultDeviceModelCode = "electromagnetic-generic-v03";
    private static readonly CommunicationModuleResponse[] CommunicationModules =
    [
        new("2g", "2G", false, true),
        new("4g", "4G", false, true),
        new("nb-iot", "NB-IoT", false, true)
    ];

    private static string? NormalizeModuleCode(string? value) =>
        string.IsNullOrWhiteSpace(value) ? null : value.Trim().ToLowerInvariant();

    private static string? NormalizeIccid(string? value) =>
        string.IsNullOrWhiteSpace(value) ? null : value.Trim();

    private static bool TryValidateCommunication(string? moduleCode, string? iccid,
        string? simPhoneNumber, out string error)
    {
        if (moduleCode is null)
        {
            error = "نوع ماژول ارتباطی الزامی است.";
            return false;
        }
        if (!CommunicationModules.Any(module => module.Code == moduleCode))
        {
            error = "نوع ماژول ارتباطی پشتیبانی نمی‌شود.";
            return false;
        }
        var module = CommunicationModules.Single(item => item.Code == moduleCode);
        if (module.RequiresSimPhoneNumber && string.IsNullOrWhiteSpace(simPhoneNumber))
        {
            error = "برای این ماژول، شمارهٔ تلفن سیم‌کارت الزامی است.";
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

    private static bool TryValidateMeterManagementFields(string? simPhoneNumber, string? simOperator,
        double? maximumAllowedFlowRate, out string? normalizedPhone, out string? normalizedOperator,
        out string? error)
    {
        normalizedPhone = string.IsNullOrWhiteSpace(simPhoneNumber) ? null : simPhoneNumber.Trim();
        normalizedOperator = string.IsNullOrWhiteSpace(simOperator) ? null : simOperator.Trim();
        error = null;
        if (normalizedPhone is { } phone)
        {
            string digits = phone.StartsWith('+') ? phone[1..] : phone;
            if (phone.Length > 32 || digits.Length == 0 || !digits.All(char.IsAsciiDigit))
                error = "شمارهٔ تلفن سیم‌کارت باید فقط رقم باشد (با + اختیاری) و حداکثر ۳۲ نویسه داشته باشد.";
        }
        if (error is null && normalizedOperator?.Length > 64)
            error = "نام اپراتور حداکثر ۶۴ نویسه باشد.";
        if (error is null && maximumAllowedFlowRate is double flow &&
            (!double.IsFinite(flow) || flow <= 0 || flow > 1_000_000_000))
            error = "حداکثر دبی مجاز باید عددی مثبت و حداکثر ۱٬۰۰۰٬۰۰۰٬۰۰۰ مترمکعب بر ساعت باشد.";
        return error is null;
    }

    private static bool TryParseOptionalInstant(string? value, out NodaTime.Instant? instant)
    {
        instant = null;
        if (string.IsNullOrWhiteSpace(value)) return true;
        if (!ApiTimestampParser.TryParseInstant(value, out var parsed)) return false;
        instant = parsed;
        return true;
    }

    private static MeterResponse ToResponse(Device device, int? recentWithinMinutes = null,
        NodaTime.Instant? evaluatedAt = null)
    {
        var now = evaluatedAt ?? NodaTime.SystemClock.Instance.GetCurrentInstant();
        bool? recentlySeen = recentWithinMinutes is int threshold
            ? device.LastSeenAt is NodaTime.Instant lastSeen &&
              lastSeen >= now - NodaTime.Duration.FromMinutes(threshold)
            : null;
        string connectionStatus = recentWithinMinutes is null || device.LastSeenAt is null
            ? "unknown"
            : recentlySeen == true ? "stable" : "unstable";

        return new MeterResponse(device.Id, device.SerialNumber,
        device.Status, device.LastSeenAt is NodaTime.Instant seenAt ? InstantPattern.ExtendedIso.Format(seenAt) : null,
        device.HasPendingCommands, device.TenantId,
        device.OperatingUnitId, device.SubscriptionId,
        device.Subscription?.SubscriberId, device.Subscription?.Subscriber?.Name,
        device.Subscription?.AccountNumber, device.OperatingUnit?.Name,
        recentlySeen, connectionStatus, recentWithinMinutes,
        device.LastPositiveCumulative, device.LastReverseCumulative, device.LastInstantaneousFlow,
        device.LastSignalStrength, ToActiveAlarmCodes(device.AlarmSnapshot),
        device.InstallationLatitude,
        device.InstallationLongitude, device.InstallationAddress,
        device.CommunicationModuleCode, device.CommunicationIccid, device.SimPhoneNumber,
        device.SimOperator, device.MaximumAllowedFlowRate, device.IsArchived,
        new DeviceModelResponse(device.DeviceModel.Code, device.DeviceModel.Name,
            device.DeviceModel.TechnologyCode, device.DeviceModel.ProtocolProfileCode,
            device.DeviceModel.IsProtocolSupported,
            device.DeviceModel.Capabilities.Select(capability => capability.Code).OrderBy(code => code).ToArray()));
    }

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
        return serial.Length == 12 && serial.All(char.IsAsciiDigit);
    }

    public sealed record CreateMeterRequest(string? SerialNumber, string? TenantCode,
        long? OperatingUnitId, string? ModelCode = null, string? CommunicationModuleCode = null,
        string? CommunicationIccid = null, string? SimPhoneNumber = null,
        string? SimOperator = null, double? MaximumAllowedFlowRate = null);
    public sealed record UpdateMeterRequest(string ModelCode, short Status,
        string? CommunicationModuleCode, string? CommunicationIccid,
        string? SimPhoneNumber = null, string? SimOperator = null,
        double? MaximumAllowedFlowRate = null);
    public sealed record CommunicationModuleResponse(string Code, string Name,
        bool RequiresSimIccid, bool RequiresSimPhoneNumber);
    public sealed record MeterAssignmentRequest(long? SubscriptionId, long? OperatingUnitId,
        double? InstallationLatitude, double? InstallationLongitude, string? InstallationAddress);
    public sealed record SetArchiveStateRequest(bool? IsArchived);
    public sealed record MeterPage(IReadOnlyList<MeterResponse> Items, int Total, int Limit, int Offset);
    public sealed record MeterSummaryResponse(int Total, int StableConnection, int UnstableConnection,
        int UnknownConnection, int WithAlerts, int RecentWithinMinutes);
    public sealed record MeterResponse(long Id, string SerialNumber, short Status,
        string? LastSeenAt, bool HasPendingCommands, long? TenantId,
        long? OperatingUnitId, long? SubscriptionId, long? SubscriberId, string? SubscriberName,
        string? AccountNumber, string? OperatingUnitName, bool? RecentlySeen,
        string ConnectionStatus, int? RecentWithinMinutes,
        double? PositiveCumulative, double? ReverseCumulative, double? InstantaneousFlow,
        int? SignalStrength, string[] ActiveAlarmCodes, double? InstallationLatitude,
        double? InstallationLongitude, string? InstallationAddress,
        string? CommunicationModuleCode, string? CommunicationIccid, string? SimPhoneNumber,
        string? SimOperator, double? MaximumAllowedFlowRate, bool IsArchived, DeviceModelResponse Model);
    public sealed record DeviceModelResponse(string Code, string Name, string TechnologyCode,
        string ProtocolProfileCode, bool IsProtocolSupported, string[] Capabilities);
}
