namespace WaterMeterServer.Infrastructure.Buffering;

internal static class DurableSpoolQuarantine
{
    public static string Move(string quarantineDirectory, string sourcePath)
    {
        var destination = Path.Combine(quarantineDirectory,
            $"{Path.GetFileNameWithoutExtension(sourcePath)}.{Guid.NewGuid():N}.json");
        File.Move(sourcePath, destination);
        return destination;
    }
}
