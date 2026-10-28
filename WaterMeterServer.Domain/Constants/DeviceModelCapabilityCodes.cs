namespace WaterMeterServer.Domain.Constants;

/// <summary>
/// Stable capability identifiers exposed by the model API and used to gate commands.
/// </summary>
public static class DeviceModelCapabilityCodes
{
    public static string ForCommand(string mode, int objectId)
    {
        if (mode is not ("read" or "write" or "record"))
            throw new ArgumentOutOfRangeException(nameof(mode), mode, "Unsupported command mode.");
        if (objectId is < 0 or > ushort.MaxValue)
            throw new ArgumentOutOfRangeException(nameof(objectId));

        return $"command.{mode}.0x{objectId:X4}";
    }
}
