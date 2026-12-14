using Microsoft.Extensions.Configuration;
using WaterMeterServer.Configuration;

namespace WaterMeterServer.Configuration.Tests;

public sealed class ApiRuntimeOptionsTests
{
    [Fact]
    public void DatabaseRuntimeOptions_RequiresConnectionStringWithoutExposingIt()
    {
        Assert.Contains("ConnectionStrings__DefaultConnection", Assert.Throws<InvalidOperationException>(
            () => DatabaseRuntimeOptions.Read(Configuration())).Message);

        const string connectionString = "Host=example;Username=user;Password=do-not-print-this";
        var options = DatabaseRuntimeOptions.Read(Configuration(
            ("ConnectionStrings:DefaultConnection", connectionString),
            ("Database:ApplyMigrationsOnStartup", "true")));

        Assert.True(options.ApplyMigrationsOnStartup);
        Assert.DoesNotContain("do-not-print-this", options.ToString());
    }

    [Fact]
    public void ConfigurationReader_BindsSectionsAndRetainsOptionDefaults()
    {
        var options = ConfigurationReader.ReadSection<MutableOptions>(Configuration(
            ("Feature:Enabled", "true"), ("Feature:Limit", "12")), "Feature");
        var defaults = ConfigurationReader.ReadSection<MutableOptions>(Configuration(), "Feature");

        Assert.True(options.Enabled);
        Assert.Equal(12, options.Limit);
        Assert.Equal(7, defaults.Limit);
    }

    [Fact]
    public void TelemetrySpoolOptions_ReadPreservesDefaultPathsAndCaps()
    {
        var defaults = TelemetrySpoolOptions.Read(Configuration());
        var configured = TelemetrySpoolOptions.Read(Configuration(
            ("Telemetry:SpoolPath", "/tmp/telemetry"),
            ("Telemetry:MaxSpoolBytes", "1234"),
            ("Telemetry:MaxReportSpoolBytes", "567")));

        Assert.Equal("/var/lib/water-meter/telemetry-spool", defaults.SpoolPath);
        Assert.Equal(268435456, defaults.MaxSpoolBytes);
        Assert.Equal(67108864, defaults.MaxReportSpoolBytes);
        Assert.Equal("/tmp/telemetry", configured.SpoolPath);
        Assert.Equal(1234, configured.MaxSpoolBytes);
        Assert.Equal(567, configured.MaxReportSpoolBytes);
    }

    [Fact]
    public void ApiBindingOptions_ReadPreservesExistingDefaults()
    {
        var options = ApiBindingOptions.Read(Configuration());

        Assert.Equal(5080, options.Port);
        Assert.Equal("http://127.0.0.1", options.ListenAddress);
        Assert.False(options.MetricsEnabled);
        Assert.Null(options.MetricsBearerToken);
    }

    [Fact]
    public void ApiBindingOptions_RequiresLongMetricsTokenOnlyWhenMetricsAreEnabled()
    {
        var exception = Assert.Throws<InvalidOperationException>(() => ApiBindingOptions.Read(Configuration(
            ("Observability:MetricsEnabled", "true"),
            ("Observability:MetricsBearerToken", new string('x', 31)))));

        Assert.Contains("32 UTF-8 bytes", exception.Message);
    }

    [Fact]
    public void ApiBindingOptions_DoesNotExposeMetricsTokenThroughDefaultToString()
    {
        const string token = "metrics-test-token-that-is-longer-than-32-bytes";
        var options = ApiBindingOptions.Read(Configuration(
            ("Observability:MetricsEnabled", "true"),
            ("Observability:MetricsBearerToken", token)));

        Assert.DoesNotContain(token, options.ToString());
    }

    [Fact]
    public void ApiTrafficOptions_UsesExistingLoginLimitAndKeepsOriginsReadOnly()
    {
        var options = ApiTrafficOptions.Read(Configuration(("Api:AllowedOrigins:0", "https://example.test")));

        Assert.Equal(10, options.LoginRateLimitPermitLimit);
        Assert.Equal(new[] { "https://example.test" }, options.AllowedOrigins);
        var origins = Assert.IsAssignableFrom<IList<string>>(options.AllowedOrigins);
        Assert.True(origins.IsReadOnly);
    }

    [Fact]
    public void ApiTrafficOptions_RejectsMissingOriginsAndInvalidRateLimit()
    {
        Assert.Throws<InvalidOperationException>(() => ApiTrafficOptions.Read(Configuration()));
        var exception = Assert.Throws<InvalidOperationException>(() => ApiTrafficOptions.Read(Configuration(
            ("Api:AllowedOrigins:0", "https://example.test"),
            ("Api:LoginRateLimitPermitLimit", "1001"))));

        Assert.Contains("LoginRateLimitPermitLimit", exception.Message);
    }

    private static IConfiguration Configuration(params (string Key, string Value)[] values) =>
        new ConfigurationBuilder()
            .AddInMemoryCollection(values.ToDictionary(item => item.Key, item => (string?)item.Value))
            .Build();

    public sealed class MutableOptions
    {
        public bool Enabled { get; set; }
        public int Limit { get; set; } = 7;
    }
}
