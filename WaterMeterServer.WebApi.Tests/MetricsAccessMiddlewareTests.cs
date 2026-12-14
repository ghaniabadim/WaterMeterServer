using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Configuration;
using WaterMeterServer.Configuration;
using WaterMeterServer.WebApi;

namespace WaterMeterServer.WebApi.Tests;

public sealed class MetricsAccessMiddlewareTests
{
    [Fact]
    public async Task NonMetricsRequestPassesThrough()
    {
        bool called = false;
        var middleware = CreateMiddleware(metricsEnabled: false, _ => { called = true; return Task.CompletedTask; });
        var context = new DefaultHttpContext();
        context.Request.Path = "/healthz";

        await middleware.InvokeAsync(context);

        Assert.True(called);
    }

    [Fact]
    public async Task DisabledMetricsAreHidden()
    {
        bool called = false;
        var middleware = CreateMiddleware(metricsEnabled: false, _ => { called = true; return Task.CompletedTask; });
        var context = MetricsContext();

        await middleware.InvokeAsync(context);

        Assert.Equal(StatusCodes.Status404NotFound, context.Response.StatusCode);
        Assert.False(called);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("wrong-token")]
    public async Task EnabledMetricsRejectMissingOrWrongBearerToken(string? token)
    {
        bool called = false;
        var middleware = CreateMiddleware(metricsEnabled: true, _ => { called = true; return Task.CompletedTask; });
        var context = MetricsContext();
        if (token is not null)
            context.Request.Headers.Authorization = $"Bearer {token}";

        await middleware.InvokeAsync(context);

        Assert.Equal(StatusCodes.Status401Unauthorized, context.Response.StatusCode);
        Assert.False(called);
    }

    [Fact]
    public async Task EnabledMetricsPassValidBearerToken()
    {
        const string token = "test-only-metrics-scrape-token-32-bytes";
        bool called = false;
        var middleware = CreateMiddleware(metricsEnabled: true, _ => { called = true; return Task.CompletedTask; }, token);
        var context = MetricsContext();
        context.Request.Headers.Authorization = $"Bearer {token}";

        await middleware.InvokeAsync(context);

        Assert.True(called);
    }

    private static MetricsAccessMiddleware CreateMiddleware(
        bool metricsEnabled, RequestDelegate next, string token = "test-only-metrics-scrape-token-32-bytes")
    {
        var values = new Dictionary<string, string?>
        {
            ["Observability:MetricsEnabled"] = metricsEnabled.ToString(),
            ["Observability:MetricsBearerToken"] = token
        };
        var configuration = new ConfigurationBuilder().AddInMemoryCollection(values).Build();
        return new MetricsAccessMiddleware(next, ApiBindingOptions.Read(configuration));
    }

    private static DefaultHttpContext MetricsContext()
    {
        var context = new DefaultHttpContext();
        context.Request.Path = "/metrics";
        return context;
    }
}
