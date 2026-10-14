using WaterMeterServer.Protocol;

namespace WaterMeterServer.Application.Services;

public sealed record CommandObjectDefinition(
    string Name,
    string Title,
    ushort Id,
    string Modes,
    int PayloadLength,
    string ValueType,
    string[]? AllowedValues);

public static class CommandObjectCatalog
{
    public static IReadOnlyList<CommandObjectDefinition> Objects { get; } =
    [
        new("RealTimeData", "تلمتری لحظه‌ای", 0x70F2, "read", 0, "none", null),
        new("AlarmStatus", "وضعیت آلارم", 0xB070, "read", 0, "none", null),
        new("DailyFrozenData", "داده فریز روزانه", 0xB05C, "read", 0, "none", null),
        new("TerminalEvents", "رویدادهای کنتور", 0x70EE, "read", 0, "none", null),
        new("Clock", "ساعت سیستم", 0x0002, "read,write", 6, "datetime", null),
        new("SecurityKey", "کلید امنیتی", 0x0067, "write", 16, "hex", null),
        new("DailyFreezeInterval", "دوره فریز روزانه", 0xB055, "read,write", 1, "enum", ["30", "60", "90", "120"]),
        new("ValveState", "وضعیت شیر/پمپ", 0x70DA, "read,write", 1, "enum", ["0", "1", "2"]),
        new("SafetyValveMask", "ماسک شیر ایمنی", 0x70B6, "read,write", 2, "uint16", null),
        new("HighFrequencyUpload", "ارسال پرتواتر", 0xB061, "read,write", 3, "hex", null),
        new("DaylightSaving", "ساعت تابستانی", 0x70C0, "read,write", 7, "hex", null),
        new("PeakShiftCoefficient", "ضریب جابه‌جایی پیک", 0x200E, "read,write", 2, "uint16", null),
        new("Imei", "IMEI مودم", 0x0016, "read", 15, "text", null),
        new("Imsi", "IMSI سیم‌کارت", 0xA013, "read", 15, "text", null),
        new("Iccid", "ICCID سیم‌کارت", 0x200A, "read", 20, "text", null),
        new("Apn", "نام APN", 0x2012, "read,write", 32, "text", null),
        new("ServerDestination", "مقصد سرور", 0x2007, "read,write", 18, "server", null),
        // Word V0.3 and the spreadsheet disagree on write permission; keep writes disabled pending a decision.
        new("PositiveCumulative", "تجمعی رفت", 0x70F4, "read", 24, "none", null),
        new("ReverseCumulative", "تجمعی برگشت", 0x70F5, "read", 20, "none", null),
        new("HourlyRecord", "رکورد ساعتی", 0xB06B, "record", 0, "none", null),
        new("DailyRecord", "رکورد روزانه رفت", 0xB033, "record", 0, "none", null),
        new("DailyReverseRecord", "رکورد روزانه برگشت", 0xB034, "record", 0, "none", null),
        new("MonthlyRecord", "رکورد ماهانه رفت", 0xB035, "record", 0, "none", null),
        new("MonthlyReverseRecord", "رکورد ماهانه برگشت", 0xB036, "record", 0, "none", null)
    ];

    public static CommandObjectDefinition? Find(string? name, int? id)
    {
        if (!string.IsNullOrWhiteSpace(name))
            return Objects.FirstOrDefault(x => string.Equals(x.Name, name, StringComparison.OrdinalIgnoreCase));
        return id is >= 0 and <= ushort.MaxValue ? Objects.FirstOrDefault(x => x.Id == id) : null;
    }

    public static bool Validate(
        byte functionCode,
        int commandId,
        byte[] payload,
        out string? error)
    {
        error = null;
        var definition = Find(null, commandId);
        if (definition is null)
        {
            error = $"Object ID 0x{commandId:X4} در کاتالوگ فرمان وجود ندارد.";
            return false;
        }

        var requiredMode = functionCode switch
        {
            0x04 => "read",
            0x05 => "write",
            0x07 or 0x08 => "record",
            _ => null
        };
        if (requiredMode is null || !definition.Modes.Split(',').Contains(requiredMode, StringComparer.Ordinal))
        {
            error = $"Object 0x{commandId:X4} برای FunctionCode 0x{functionCode:X2} مجاز نیست.";
            return false;
        }

        var expectedLength = functionCode switch
        {
            0x04 => 0,
            0x07 => 7,
            0x08 => 1,
            _ => definition.PayloadLength
        };
        if (payload.Length != expectedLength)
        {
            error = $"طول payload برای Object 0x{commandId:X4} باید دقیقاً {expectedLength} بایت باشد.";
            return false;
        }

        if (functionCode == 0x05 && !RemoteDataObjectRules.IsValidWritePayload(
                (ushort)commandId, payload, out error))
            return false;

        return true;
    }
}
