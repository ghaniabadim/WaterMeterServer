using Microsoft.AspNetCore.Builder;
using System.Globalization;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Microsoft.AspNetCore.Http.Features;
using Microsoft.EntityFrameworkCore;
using NodaTime;
using WaterMeterServer.Application.Services;
using WaterMeterServer.Domain.Constants;
using WaterMeterServer.Domain.Entities;
using WaterMeterServer.Domain.Interfaces;
using WaterMeterServer.Infrastructure.Persistence;
using WaterMeterServer.Protocol;

namespace WaterMeterServer.WebApi;

public static class SmartCommandEndpoints
{
    private static IReadOnlyList<CommandObjectDefinition> Objects => CommandObjectCatalog.Objects;
    private static readonly IReadOnlyList<CommandCatalogOperation> Operations =
    [
        new("read", "خواندن داده", ProtocolConstants.FunCodeReadData, "read"),
        new("write", "نوشتن داده", ProtocolConstants.FunCodeWriteData, "write"),
        new("readByStartTime", "خواندن از زمان شروع", ProtocolConstants.FunCodeReadRecordsByTime, "record"),
        new("readByRecords", "خواندن تعداد رکورد اخیر", ProtocolConstants.FunCodeReadRecentRecords, "record"),
        new("firmware", "ارتقای فریمور", ProtocolConstants.FunCodeDataDistribution, null)
    ];

    public static IEndpointRouteBuilder MapSmartCommandEndpoints(this IEndpointRouteBuilder endpoints)
    {
        foreach (var api in new[] { endpoints.MapGroup("/api"), endpoints.MapGroup("/api/v1"), endpoints.MapGroup("/api/v2") })
        {

        api.MapGet("/command-catalog", async (
            HttpContext http, WaterMeterDbContext db, string? serialNumber, CancellationToken ct) =>
        {
            HashSet<string>? capabilityCodes = null;
            bool supportsFirmware = true;
            if (serialNumber is not null)
            {
                var serial = serialNumber.Trim();
                if (serial.Length != 12 || !serial.All(char.IsAsciiDigit))
                    return Results.BadRequest(new { message = "serialNumber باید دقیقاً ۱۲ رقم باشد." });

                var scope = ApiAccessContext.Get(http);
                var meter = await ApiAccessContext.WithinScope(db.Devices.AsNoTracking(), scope)
                    .Include(device => device.DeviceModel)
                    .ThenInclude(model => model.Capabilities)
                    .SingleOrDefaultAsync(device => device.SerialNumber == serial, ct);
                if (meter is null)
                    return Results.NotFound(new { message = "کنتور در محدودهٔ دسترسی پیدا نشد." });

                capabilityCodes = meter.DeviceModel.Capabilities
                    .Select(capability => capability.Code).ToHashSet(StringComparer.Ordinal);
                supportsFirmware = meter.DeviceModel.IsProtocolSupported;
            }

            var objects = Objects.Select(definition => new
                {
                    Definition = definition,
                    Modes = definition.Modes.Split(',').Where(mode => capabilityCodes is null ||
                        capabilityCodes.Contains(DeviceModelCapabilityCodes.ForCommand(mode, definition.Id))).ToArray()
                })
                .Where(item => item.Modes.Length > 0)
                .ToArray();
            var availableModes = objects.SelectMany(item => item.Modes).ToHashSet(StringComparer.Ordinal);

            return Results.Ok(new
            {
                operations = Operations.Where(operation => operation.CapabilityMode is null
                        ? supportsFirmware
                        : capabilityCodes is null || availableModes.Contains(operation.CapabilityMode))
                    .Select(operation => new
                    {
                        name = operation.Name, title = operation.Title, functionCode = operation.FunctionCode
                    }),
                objects = objects.Select(item => new
                {
                    item.Definition.Name, item.Definition.Title,
                    objectId = $"0x{item.Definition.Id:X4}", item.Definition.Id,
                    modes = item.Modes, item.Definition.PayloadLength, item.Definition.ValueType,
                    item.Definition.AllowedValues, schema = DescribeInputSchema(item.Definition)
                })
            });
        });

        api.MapPost("/meters/{serialNumber}/commands", async (
            HttpRequest http, string serialNumber, SmartCommandRequest request,
            WaterMeterDbContext db,
            WaterMeterServer.Application.Services.CommandSubmissionService submissions,
            CancellationToken ct) =>
        {
            var accessScope = ApiAccessContext.Get(http.HttpContext);
            var idempotencyKey = http.Headers["Idempotency-Key"].ToString();
            if (string.IsNullOrWhiteSpace(idempotencyKey))
                return Results.BadRequest(new { message = "هدر Idempotency-Key الزامی است." });

            var operation = request.Operation?.Trim();
            if (operation is not ("read" or "write" or "readByStartTime" or "readByRecords"))
                return Results.BadRequest(new { message = "عملیات نامعتبر است. از کاتالوگ API استفاده کنید." });
            var requiredPermission = operation == "write" ? "commands.write" : "commands.read";
            if (!accessScope.HasPermission(requiredPermission))
                return Results.StatusCode(StatusCodes.Status403Forbidden);

            var definition = ResolveObject(request.ObjectName, request.ObjectId);
            if (definition is null)
                return Results.BadRequest(new { message = "Object انتخاب‌شده در کاتالوگ وجود ندارد." });

            var requiredMode = operation switch
            {
                "write" => "write",
                "read" => "read",
                _ => "record"
            };
            if (!definition.Modes.Split(',').Contains(requiredMode))
                return Results.BadRequest(new { message = $"این Object برای عملیات {operation} مجاز نیست." });

            byte functionCode;
            byte[] payload;
            switch (operation)
            {
                case "read":
                    functionCode = ProtocolConstants.FunCodeReadData;
                    payload = Array.Empty<byte>();
                    break;
                case "write":
                    functionCode = ProtocolConstants.FunCodeWriteData;
                    try
                    {
                        payload = EncodeValue(request.Value, request.PayloadBase64, definition);
                    }
                    catch (Exception ex) when (ex is FormatException or ArgumentException)
                    {
                        return Results.BadRequest(new { message = ex.Message });
                    }
                    if (payload.Length == 0)
                        return Results.BadRequest(new { message = "برای write، payloadBase64 الزامی است." });
                    if (definition.PayloadLength > 0 && payload.Length != definition.PayloadLength)
                        return Results.BadRequest(new { message = $"طول مقدار باید دقیقاً {definition.PayloadLength} بایت باشد." });
                    if (!RemoteDataObjectRules.IsValidWritePayload(definition.Id, payload, out var payloadError))
                        return Results.BadRequest(new { message = payloadError });
                    break;
                case "readByStartTime":
                    functionCode = ProtocolConstants.FunCodeReadRecordsByTime;
                    if (!DateTime.TryParse(request.StartTime, CultureInfo.InvariantCulture,
                        DateTimeStyles.AssumeUniversal | DateTimeStyles.AdjustToUniversal, out var start))
                        return Results.BadRequest(new { message = "StartTime باید ISO-8601 معتبر باشد." });
                    if (request.RecordLimit is < 1 or > 255)
                        return Results.BadRequest(new { message = "RecordLimit باید بین 1 و 255 باشد." });
                    payload = BuildBcdTime(start, (byte)request.RecordLimit!);
                    break;
                default:
                    functionCode = ProtocolConstants.FunCodeReadRecentRecords;
                    if (request.RecordCount is < 1 or > 255)
                        return Results.BadRequest(new { message = "RecordCount باید بین 1 و 255 باشد." });
                    payload = new[] { (byte)request.RecordCount! };
                    break;
            }

            WaterMeterServer.Application.Services.CommandSubmissionResult result;
            try
            {
                result = await submissions.SubmitAsync(
                    serialNumber,
                    functionCode,
                    [new WaterMeterServer.Application.Services.CommandSubmissionItem(definition.Id, payload)],
                    ct,
                    idempotencyKey,
                    accessScope);
            }
            catch (ArgumentException ex)
            {
                return Results.BadRequest(new { message = ex.Message });
            }
            if (!result.Found)
                return Results.NotFound(new { message = "کنتور پیدا نشد." });
            if (result.IdempotencyConflict)
                return Results.Conflict(new { message = "Idempotency-Key قبلاً برای محتوای دیگری استفاده شده است." });
            var requestId = result.RequestIds[0];
            await ApiAccessContext.AuditSensitiveOperationAsync(http.HttpContext, "command.submit", serialNumber,
                new { requestId, operation, objectId = definition.Id, replayed = result.Replayed }, ct);

            return Results.Accepted(ApiResourceLocation.For(http.HttpContext, $"requests/{requestId}"), new
            {
                requestId, meter = serialNumber, operation,
                objectName = definition.Name, objectId = $"0x{definition.Id:X4}",
                status = "Pending", replayed = result.Replayed
            });
        });

        api.MapPost("/meters/{serialNumber}/firmware", async (
            string serialNumber, HttpRequest http, WaterMeterDbContext db,
            IFirmwareStorageService storage, IConfiguration config, CancellationToken ct) =>
        {
            var accessScope = ApiAccessContext.Get(http.HttpContext);
            if (!accessScope.HasPermission("firmware.manage"))
                return Results.StatusCode(StatusCodes.Status403Forbidden);
            var device = await ApiAccessContext.WithinScope(db.Devices, accessScope)
                .SingleOrDefaultAsync(x => x.SerialNumber == serialNumber, ct);
            if (device is null)
                return Results.NotFound(new { message = "کنتور پیدا نشد." });

            var requestSizeFeature = http.HttpContext.Features.Get<IHttpMaxRequestBodySizeFeature>();
            if (requestSizeFeature is { IsReadOnly: false })
                requestSizeFeature.MaxRequestBodySize = 101L * 1024 * 1024;
            if (!http.HasFormContentType)
                return Results.BadRequest(new { message = "درخواست باید multipart/form-data باشد." });

            var form = await http.ReadFormAsync(ct);
            var file = form.Files.GetFile("file");
            var targetVersion = form["targetVersion"].ToString().Trim();
            var currentVersion = form["currentVersion"].ToString().Trim();
            if (file is null || file.Length == 0)
                return Results.BadRequest(new { message = "فایل فریمور الزامی است." });
            if (string.IsNullOrWhiteSpace(targetVersion) || targetVersion.Length > 64 ||
                string.IsNullOrWhiteSpace(currentVersion) || currentVersion.Length > 64)
                return Results.BadRequest(new { message = "currentVersion و targetVersion الزامی هستند." });
            if (file.Length > 100 * 1024 * 1024)
                return Results.BadRequest(new { message = "حداکثر اندازه فریمور 100MB است." });

            var root = config["Firmware:RootPath"] ?? "/var/lib/water-meter/firmware";
            Directory.CreateDirectory(root);
            var safeVersion = string.Concat(targetVersion.Where(character =>
                char.IsAsciiLetterOrDigit(character) || character is '-' or '_'));
            if (safeVersion.Length == 0)
                return Results.BadRequest(new { message = "targetVersion باید شامل حرف یا رقم باشد." });

            var path = Path.Combine(root, $"meter-{device.Id}-{safeVersion}-{Guid.NewGuid():N}.bin");
            var persisted = false;
            try
            {
                await using (var stream = File.Create(path))
                    await file.CopyToAsync(stream, ct);

                var crc = await storage.CalculateCrc32Async(path, ct);
                var now = DateTime.UtcNow;
                var activeRequests = await db.FirmwareUpgradeRequests
                    .Where(x => x.MeterId == serialNumber &&
                                x.State != UpgradeState.Completed && x.State != UpgradeState.Failed)
                    .ToListAsync(ct);
                var expiredRequests = activeRequests
                    .Where(x => FirmwareUpgradePolicy.HasExceededOperationDeadline(x, now))
                    .ToArray();
                foreach (var expiredRequest in expiredRequests)
                    FirmwareUpgradePolicy.Expire(expiredRequest, now);
                if (expiredRequests.Length > 0)
                    await db.SaveChangesAsync(ct);

                var active = activeRequests.Any(FirmwareUpgradePolicy.IsActive);
                if (active)
                    return Results.Conflict(new { message = "برای این کنتور یک ارتقای فریمور فعال وجود دارد." });

                var request = new FirmwareUpgradeRequest
                {
                    MeterId = serialNumber, TargetVersion = targetVersion, FilePath = path,
                    FileSize = checked((int)file.Length), FileCrc32 = crc,
                    ChunkSize = 256, State = UpgradeState.Idle
                };
                db.FirmwareUpgradeRequests.Add(request);
                await db.SaveChangesAsync(ct);
                persisted = true;
                await ApiAccessContext.AuditSensitiveOperationAsync(http.HttpContext, "firmware.submit", serialNumber,
                    new { requestId = request.Id, targetVersion, fileSize = request.FileSize, crc32 = $"0x{crc:X8}" }, ct);
                return Results.Accepted(ApiResourceLocation.For(http.HttpContext, $"firmware/{request.Id}"), new
                {
                    requestId = request.Id, meter = serialNumber, targetVersion,
                    fileSize = request.FileSize, crc32 = $"0x{crc:X8}", status = request.State.ToString()
                });
            }
            finally
            {
                if (!persisted && File.Exists(path))
                    File.Delete(path);
            }
        });

        api.MapGet("/firmware/{id:long}", async (
            HttpContext http, long id, WaterMeterDbContext db, CancellationToken ct) =>
        {
            var accessScope = ApiAccessContext.Get(http);
            var allowedDevices = ApiAccessContext.WithinScope(db.Devices.AsNoTracking(), accessScope);
            var item = await db.FirmwareUpgradeRequests.AsNoTracking()
                .Where(x => x.Id == id && allowedDevices.Any(device => device.SerialNumber == x.MeterId))
                .SingleOrDefaultAsync(ct);
            return item is null ? Results.NotFound() : Results.Ok(new
            {
                item.Id, item.MeterId, item.TargetVersion, item.FileSize,
                crc32 = $"0x{item.FileCrc32:X8}", state = item.State.ToString(),
                item.CurrentOffset, item.ChunkSize, item.LastErrorMessage,
                item.CreatedAt, item.LastUpdatedAt
            });
        });

        }

        return endpoints;
    }

    private static CommandObjectDefinition? ResolveObject(string? name, int? id) => CommandObjectCatalog.Find(name, id);

    private static CommandInputSchema? DescribeInputSchema(CommandObjectDefinition definition)
    {
        if (!definition.Modes.Split(',').Contains("write", StringComparer.Ordinal)) return null;
        var input = definition.ValueType switch
        {
            "enum" => new CommandInputSchema("value", "string", "enum", definition.PayloadLength,
                null, null, definition.AllowedValues, true, "یکی از allowedValues را ارسال کنید."),
            "uint16" => new CommandInputSchema("value", "integer", "uint16-big-endian", definition.PayloadLength,
                0, definition.Id == 0x200E ? 10 : ushort.MaxValue, null, true,
                "مقدار به‌صورت unsigned 16-bit و big-endian رمزگذاری می‌شود."),
            "hex" => new CommandInputSchema("value", "string", "hex", definition.PayloadLength,
                null, null, null, true, $"دقیقاً {definition.PayloadLength * 2} رقم hex؛ فاصله قابل حذف است."),
            "text" => new CommandInputSchema("value", "string", "ascii", definition.PayloadLength,
                null, null, null, true, "حداکثر طول برابر payloadLength است؛ مقدار کوتاه‌تر با NUL پر می‌شود."),
            "datetime" => new CommandInputSchema("value", "string", "date-time", definition.PayloadLength,
                null, null, null, true, "زمان ISO 8601؛ شش بایت BCD ارسال می‌شود."),
            "server" => new CommandInputSchema("value", "string", "ipv4:port", definition.PayloadLength,
                null, null, null, true, "نشانی IPv4 و پورت ۰ تا ۶۵۵۳۵؛ IP تا ۱۶ نویسه با NUL پر می‌شود."),
            _ => null
        };

        if (input is null) return null;
        if (definition.Id == 0xB055) return input with { AllowedValues = ["30", "60", "90", "120"] };
        if (definition.Id == 0x70DA) return input with { AllowedValues = ["0", "1", "2"] };
        return input;
    }

    private static byte[] DecodePayload(string? value) =>
        string.IsNullOrWhiteSpace(value) ? Array.Empty<byte>() : Convert.FromBase64String(value);

    private static byte[] BuildBcdTime(DateTime value, byte limit) => new[]
    {
        Utils.ByteToBcd(value.Year % 100), Utils.ByteToBcd(value.Month), Utils.ByteToBcd(value.Day),
        Utils.ByteToBcd(value.Hour), Utils.ByteToBcd(value.Minute), Utils.ByteToBcd(value.Second), limit
    };

    public sealed record SmartCommandRequest(
        string? Operation, string? ObjectName, int? ObjectId, string? Value, string? PayloadBase64,
        string? StartTime, int? RecordLimit, int? RecordCount);
    private static byte[] EncodeValue(string? value, string? payloadBase64, CommandObjectDefinition definition)
    {
        if (!string.IsNullOrWhiteSpace(payloadBase64))
            return Convert.FromBase64String(payloadBase64);
        if (string.IsNullOrWhiteSpace(value))
            return Array.Empty<byte>();

        if (definition.AllowedValues is not null && !definition.AllowedValues.Contains(value))
            throw new ArgumentException($"مقدار مجاز برای {definition.Name}: {string.Join(", ", definition.AllowedValues)}");

        return definition.ValueType switch
        {
            "byte" when byte.TryParse(value, out var b) => new[] { b },
            "enum" when byte.TryParse(value, out var enumValue) => new[] { enumValue },
            "uint16" when ushort.TryParse(value, out var u) => new[] { (byte)(u >> 8), (byte)u },
            "hex" => Convert.FromHexString(value.Replace(" ", "")),
            "text" when value.Length > definition.PayloadLength => throw new ArgumentException(
                $"مقدار {definition.Name} حداکثر {definition.PayloadLength} نویسه است."),
            "text" when value.Any(character => character > 0x7F) => throw new ArgumentException(
                $"مقدار {definition.Name} باید ASCII باشد."),
            "text" => System.Text.Encoding.ASCII.GetBytes(value.PadRight(definition.PayloadLength, '\0')),
            "datetime" when DateTime.TryParse(value, CultureInfo.InvariantCulture,
                DateTimeStyles.AssumeUniversal | DateTimeStyles.AdjustToUniversal, out var dt) =>
                BuildBcdTime(dt, 0)[..6],
            "server" => EncodeServer(value),
            _ => throw new ArgumentException("مقدار واردشده معتبر نیست.")
        };
    }

    private static byte[] EncodeServer(string value)
    {
        var parts = value.Split(':', 2);
        if (parts.Length != 2 || !System.Net.IPAddress.TryParse(parts[0], out var address) ||
            address.AddressFamily != System.Net.Sockets.AddressFamily.InterNetwork ||
            !ushort.TryParse(parts[1], out var port))
            throw new ArgumentException("مقصد سرور باید به شکل IP:Port باشد.");
        var ip = System.Text.Encoding.ASCII.GetBytes(parts[0]);
        if (ip.Length > 16) throw new ArgumentException("IP حداکثر ۱۶ بایت است.");
        return ip.Concat(new byte[16 - ip.Length]).Concat(new[] { (byte)(port >> 8), (byte)port }).ToArray();
    }

    public sealed record CommandInputSchema(string Field, string Type, string? Format, int PayloadLength,
        int? Minimum, int? Maximum, string[]? AllowedValues, bool PayloadBase64Allowed, string Description);

    private sealed record CommandCatalogOperation(string Name, string Title, byte FunctionCode,
        string? CapabilityMode);
}
