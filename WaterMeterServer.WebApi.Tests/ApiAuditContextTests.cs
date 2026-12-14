using System.Net;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using WaterMeterServer.Domain.Interfaces;
using WaterMeterServer.Domain.Models;
using WaterMeterServer.WebApi;

namespace WaterMeterServer.WebApi.Tests;

public sealed class ApiAuditContextTests
{
    [Fact]
    public async Task SensitiveOperationAuditDelegatesScopeAndRequestMetadataToWriter()
    {
        var writer = new CapturingApiAuditWriter();
        var services = new ServiceCollection().AddSingleton<IApiAuditWriter>(writer).BuildServiceProvider();
        var context = new DefaultHttpContext { RequestServices = services, TraceIdentifier = "audit-trace" };
        context.Connection.RemoteIpAddress = IPAddress.Parse("127.0.0.9");
        var scope = new ApiAccessScope(ApiRole.TenantOperator, 42, UserId: 7);
        ApiAccessContext.Set(context, scope);
        var outcome = new { id = 15 };

        await ApiAccessContext.AuditSensitiveOperationAsync(
            context, "meter.update", "meter-15", outcome, CancellationToken.None);

        Assert.Same(scope, writer.Scope);
        Assert.Equal("meter.update", writer.Action);
        Assert.Equal("meter-15", writer.Meter);
        Assert.Same(outcome, writer.Outcome);
        Assert.Equal("127.0.0.9", writer.ClientIp);
        Assert.Equal("audit-trace", writer.TraceId);
    }

    private sealed class CapturingApiAuditWriter : IApiAuditWriter
    {
        public ApiAccessScope? Scope { get; private set; }
        public string? Action { get; private set; }
        public string? Meter { get; private set; }
        public object? Outcome { get; private set; }
        public string? ClientIp { get; private set; }
        public string? TraceId { get; private set; }

        public Task WriteSensitiveOperationAsync(ApiAccessScope scope, string action, string meter,
            object outcome, string? clientIp, string traceId, CancellationToken cancellationToken)
        {
            Scope = scope;
            Action = action;
            Meter = meter;
            Outcome = outcome;
            ClientIp = clientIp;
            TraceId = traceId;
            return Task.CompletedTask;
        }
    }
}
