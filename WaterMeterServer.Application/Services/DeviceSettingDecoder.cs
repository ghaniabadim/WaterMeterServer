using System.Buffers.Binary;
using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Text.Json;
using WaterMeterServer.Domain.Entities;

namespace WaterMeterServer.Application.Services;

public sealed record DecodedDeviceSetting(string ValueType, string ValueJson);

/// <summary>
/// Explicit decoders for electromagnetic V0.3 configuration objects whose field
/// layout and value semantics are documented or already enforced by this release.
/// Unknown/reserved data is preserved where safe; unsupported objects are omitted.
/// </summary>
public static class DeviceSettingDecoder
{
    public static bool TryDecode(ushort objectId, ReadOnlySpan<byte> payload, out DecodedDeviceSetting? decoded)
    {
        decoded = null;
        object? value = objectId switch
        {
            0x0002 => DecodeClock(payload),
            0x2007 => DecodeServerDestination(payload),
            0x70B6 => DecodeSafetyMask(payload),
            0xB055 => DecodeFreezeInterval(payload),
            0xB061 => DecodeHighFrequencyUpload(payload),
            0x70C0 => DecodeDaylightSaving(payload),
            0x70DA => DecodeValveState(payload),
            0x200E => DecodePeakShift(payload),
            0x0016 => DecodeAscii(payload, 15),
            0xA013 => DecodeAscii(payload, 15),
            0x200A => DecodeAscii(payload, 20),
            0x2012 => DecodeAscii(payload, 32),
            // 0067 is deliberately excluded: it contains the customer security key.
            _ => null
        };

        if (value is null)
            return false;

        var valueType = objectId switch
        {
            0x0002 => "date-time",
            0x2007 => "ipv4-port",
            0x70B6 => "bit-mask",
            0xB055 => "minutes",
            0xB061 => "upload-schedule",
            0x70C0 => "daylight-saving",
            0x70DA => "enum",
            0x200E => "uint16",
            _ => "text"
        };
        decoded = new DecodedDeviceSetting(valueType, JsonSerializer.Serialize(value));
        return true;
    }

    private static object? DecodeClock(ReadOnlySpan<byte> data)
    {
        if (data.Length != 6 || !TryBcd(data[0], 99, out var year) ||
            !TryBcd(data[1], 12, out var month) || month == 0 ||
            !TryBcd(data[2], 31, out var day) || day == 0 ||
            !TryBcd(data[3], 23, out var hour) ||
            !TryBcd(data[4], 59, out var minute) ||
            !TryBcd(data[5], 59, out var second))
            return null;
        try
        {
            return new DateTimeOffset(2000 + year, month, day, hour, minute, second, TimeSpan.Zero);
        }
        catch (ArgumentOutOfRangeException) { return null; }
    }

    private static object? DecodeServerDestination(ReadOnlySpan<byte> data)
    {
        if (data.Length != 18) return null;
        var addressText = DecodeAscii(data[..16]);
        var port = BinaryPrimitives.ReadUInt16BigEndian(data[16..]);
        if (addressText is null || !IPAddress.TryParse(addressText, out var address) ||
            address.AddressFamily != AddressFamily.InterNetwork)
            return null;
        return new { address = address.ToString(), port };
    }

    private static object? DecodeSafetyMask(ReadOnlySpan<byte> data)
    {
        if (data.Length != 2) return null;
        var mask = BinaryPrimitives.ReadUInt16BigEndian(data);
        string[] actions = [
            "IsolationDoorOpen", "OverLimitWater", "PowerCableDisconnect",
            "ControlCableDisconnect", "LowBalance", "MeterDisconnect", "MagneticInterference"
        ];
        return new
        {
            mask = $"0x{mask:X4}",
            enabledActions = actions.Where((_, bit) => (mask & (1 << bit)) != 0).ToArray(),
            reservedBits = $"0x{(mask & 0xFF80):X4}"
        };
    }

    private static object? DecodeFreezeInterval(ReadOnlySpan<byte> data) =>
        data.Length == 1 && data[0] is 30 or 60 or 90 or 120
            ? new { minutes = (int)data[0] }
            : null;

    private static object? DecodeHighFrequencyUpload(ReadOnlySpan<byte> data)
    {
        if (data.Length != 3 || !TryBcd(data[1], 23, out var hour) || !TryBcd(data[2], 59, out var minute))
            return null;
        // The protocol defines the interval byte but does not resolve its unit here.
        return new { intervalCode = (int)data[0], startTime = $"{hour:D2}:{minute:D2}" };
    }

    private static object? DecodeDaylightSaving(ReadOnlySpan<byte> data)
    {
        if (data.Length != 7 || !TryBcd(data[0], 12, out var startMonth) || startMonth == 0 ||
            !TryBcd(data[1], 31, out var startDay) || startDay == 0 ||
            !TryBcd(data[2], 23, out var startHour) ||
            !TryBcd(data[3], 12, out var endMonth) || endMonth == 0 ||
            !TryBcd(data[4], 31, out var endDay) || endDay == 0 ||
            !TryBcd(data[5], 23, out var endHour))
            return null;
        var adjustmentUnits = unchecked((sbyte)data[6]);
        if (adjustmentUnits is < -12 or > 12) return null;
        return new
        {
            start = $"{startMonth:D2}-{startDay:D2}T{startHour:D2}:00",
            end = $"{endMonth:D2}-{endDay:D2}T{endHour:D2}:00",
            adjustmentMinutes = adjustmentUnits * 10
        };
    }

    private static object? DecodeValveState(ReadOnlySpan<byte> data)
    {
        if (data.Length != 1 || data[0] > 2) return null;
        var label = data[0] switch
        {
            0 => "Exit Lock",
            1 => "Lock Open (Valve Closed)",
            2 => "Lock Closed (Valve Open)",
            _ => throw new InvalidOperationException()
        };
        return new { code = (int)data[0], label };
    }

    private static object? DecodePeakShift(ReadOnlySpan<byte> data)
    {
        if (data.Length != 2) return null;
        var value = BinaryPrimitives.ReadUInt16BigEndian(data);
        return value <= 10 ? new { value } : null;
    }

    private static string? DecodeAscii(ReadOnlySpan<byte> data)
    {
        if (data.IsEmpty || !IsAscii(data)) return null;
        return Encoding.ASCII.GetString(data).Trim('\0', ' ');
    }

    private static string? DecodeAscii(ReadOnlySpan<byte> data, int expectedLength) =>
        data.Length == expectedLength ? DecodeAscii(data) : null;

    private static bool IsAscii(ReadOnlySpan<byte> data)
    {
        foreach (var value in data)
            if (value > 0x7F) return false;
        return true;
    }

    private static bool TryBcd(byte value, int maximum, out int parsed)
    {
        var tens = value >> 4;
        var ones = value & 0x0F;
        parsed = tens * 10 + ones;
        return tens <= 9 && ones <= 9 && parsed <= maximum;
    }
}
