using NodaTime;
using NodaTime.Text;

namespace WaterMeterServer.WebApi;

internal static class ApiTimestampParser
{
    public static bool TryParseInstant(string? value, out Instant instant)
    {
        instant = default;
        if (string.IsNullOrWhiteSpace(value)) return false;

        var parsed = OffsetDateTimePattern.ExtendedIso.Parse(value);
        if (!parsed.Success) return false;

        instant = parsed.Value.ToInstant();
        return true;
    }
}
