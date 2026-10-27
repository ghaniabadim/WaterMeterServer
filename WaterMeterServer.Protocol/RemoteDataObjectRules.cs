namespace WaterMeterServer.Protocol;

/// <summary>
/// Protocol-defined validation rules for remote data object values.
/// </summary>
public static class RemoteDataObjectRules
{
    public static bool IsValidWritePayload(ushort objectId, ReadOnlySpan<byte> payload, out string? error)
    {
        error = null;

        if (objectId != 0x70DA)
        {
            if (objectId == 0x2012 && ContainsNonAscii(payload))
            {
                error = "2012 payload must contain ASCII bytes only.";
                return false;
            }
            if (objectId == 0x2007 && !IsValidServerDestination(payload))
            {
                error = "2007 payload must contain a NUL-padded IPv4 address and a two-byte port.";
                return false;
            }

            if (objectId == 0xB055)
            {
                if (payload.Length != 1)
                {
                    error = "B055 payload must be exactly one byte.";
                    return false;
                }
                if (payload[0] is not (30 or 60 or 90 or 120))
                {
                    error = "B055 value must be 30, 60, 90, or 120 minutes.";
                    return false;
                }
            }
            else if (objectId == 0x200E)
            {
                if (payload.Length != 2)
                {
                    error = "200E payload must be exactly two bytes.";
                    return false;
                }
                if ((payload[0] << 8 | payload[1]) > 10)
                {
                    error = "200E value must be between 0 and 10.";
                    return false;
                }
            }
            return true;
        }

        if (payload.Length != 1)
        {
            error = "70DA payload must be exactly one byte.";
            return false;
        }

        if (payload[0] > 2)
        {
            error = "70DA value must be 0, 1, or 2.";
            return false;
        }

        return true;
    }

    private static bool IsValidServerDestination(ReadOnlySpan<byte> payload)
    {
        if (payload.Length != 18) return false;
        var addressField = payload[..16];
        var terminator = addressField.IndexOf((byte)0);
        var text = terminator < 0 ? addressField : addressField[..terminator];
        if (text.Length == 0 || ContainsNonAscii(text)) return false;
        if (terminator >= 0)
        {
            foreach (var value in addressField[(terminator + 1)..])
                if (value != 0) return false;
        }
        var addressText = System.Text.Encoding.ASCII.GetString(text);
        return System.Net.IPAddress.TryParse(addressText, out var address) &&
            address.AddressFamily == System.Net.Sockets.AddressFamily.InterNetwork;
    }

    private static bool ContainsNonAscii(ReadOnlySpan<byte> payload)
    {
        foreach (var value in payload)
            if (value > 0x7F) return true;
        return false;
    }
}
