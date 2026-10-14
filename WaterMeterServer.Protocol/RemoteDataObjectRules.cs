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
}
