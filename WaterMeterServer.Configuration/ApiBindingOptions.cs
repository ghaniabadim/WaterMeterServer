using System.Text;
using Microsoft.Extensions.Configuration;

namespace WaterMeterServer.Configuration;

/// <summary>Validated HTTP bind and metrics access settings.</summary>
public sealed class ApiBindingOptions
{
    public int Port { get; }
    public string ListenAddress { get; }
    public bool MetricsEnabled { get; }
    public string? MetricsBearerToken { get; }

    private ApiBindingOptions(int port, string listenAddress, bool metricsEnabled, string? metricsBearerToken)
    {
        Port = port;
        ListenAddress = listenAddress;
        MetricsEnabled = metricsEnabled;
        MetricsBearerToken = metricsBearerToken;
    }

    public static ApiBindingOptions Read(IConfiguration configuration)
    {
        var port = configuration.GetValue<int?>("Api:Port") ?? 5080;
        if (port is < 1 or > 65535)
            throw new InvalidOperationException("Api:Port must be between 1 and 65535.");

        var listenAddress = configuration["Api:Listen"] ?? "http://127.0.0.1";
        var metricsEnabled = configuration.GetValue<bool>("Observability:MetricsEnabled");
        var metricsBearerToken = configuration["Observability:MetricsBearerToken"];
        if (metricsEnabled && string.IsNullOrWhiteSpace(metricsBearerToken))
            throw new InvalidOperationException(
                "Observability__MetricsBearerToken must be configured when metrics are enabled.");
        if (metricsEnabled && Encoding.UTF8.GetByteCount(metricsBearerToken!) < 32)
            throw new InvalidOperationException(
                "Observability__MetricsBearerToken must contain at least 32 UTF-8 bytes when metrics are enabled.");

        return new ApiBindingOptions(port, listenAddress, metricsEnabled, metricsBearerToken);
    }
}
