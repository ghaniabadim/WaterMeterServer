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
            return true;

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
