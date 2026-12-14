using Microsoft.Extensions.Configuration;

namespace WaterMeterServer.Configuration;

public sealed class TelemetrySpoolOptions
{
    public string SpoolPath { get; }
    public long MaxSpoolBytes { get; }
    public long MaxReportSpoolBytes { get; }

    private TelemetrySpoolOptions(string spoolPath, long maxSpoolBytes, long maxReportSpoolBytes)
    {
        SpoolPath = spoolPath;
        MaxSpoolBytes = maxSpoolBytes;
        MaxReportSpoolBytes = maxReportSpoolBytes;
    }

    public static TelemetrySpoolOptions Read(IConfiguration configuration) => new(
        configuration["Telemetry:SpoolPath"] ?? "/var/lib/water-meter/telemetry-spool",
        configuration.GetValue<long?>("Telemetry:MaxSpoolBytes") ?? 268435456,
        configuration.GetValue<long?>("Telemetry:MaxReportSpoolBytes") ?? 67108864);
}
