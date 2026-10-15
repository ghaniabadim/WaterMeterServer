using Microsoft.EntityFrameworkCore;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Logging;
using Npgsql;
using Prometheus;
using System.Security.Cryptography;
using WaterMeterServer.Application.BackgroundWorkers;
using WaterMeterServer.Application.Dispatchers;
using WaterMeterServer.Application.Services;
using WaterMeterServer.Domain.Interfaces;
using WaterMeterServer.Infrastructure.Buffering;
using WaterMeterServer.Infrastructure.Logging;
using WaterMeterServer.Infrastructure.Persistence;
using WaterMeterServer.Infrastructure.Security;
using WaterMeterServer.Infrastructure.Services;
using WaterMeterServer.Infrastructure.Stores;
using WaterMeterServer.Networking;
using WaterMeterServer.Protocol;
using WorkerService.Api;

namespace WorkerService
{
    public class Program
    {
        public static async Task<int> Main(string[] args)
        {
            if (args is ["--healthcheck"])
                return await CheckHealthAsync();

            var builder = WebApplication.CreateBuilder(args);
            var retentionOptions = new RetentionOptions
            {
                Enabled = builder.Configuration.GetValue<bool?>("Retention:Enabled") ?? false,
                IntervalHours = builder.Configuration.GetValue<int?>("Retention:IntervalHours") ?? 24,
                BatchSize = builder.Configuration.GetValue<int?>("Retention:BatchSize") ?? 1000,
                SystemEventLogDays = builder.Configuration.GetValue<int?>("Retention:SystemEventLogDays") ?? 0,
                CommunicationLogDays = builder.Configuration.GetValue<int?>("Retention:CommunicationLogDays") ?? 0,
                TelemetryRecordDays = builder.Configuration.GetValue<int?>("Retention:TelemetryRecordDays") ?? 0,
                RawRecordDays = builder.Configuration.GetValue<int?>("Retention:RawRecordDays") ?? 0,
                DailyFrozenLogDays = builder.Configuration.GetValue<int?>("Retention:DailyFrozenLogDays") ?? 0,
                AlarmStatusLogDays = builder.Configuration.GetValue<int?>("Retention:AlarmStatusLogDays") ?? 0
            };
            retentionOptions.Validate();
            builder.Services.AddSingleton(retentionOptions);

            var connectionString = builder.Configuration.GetConnectionString("DefaultConnection");
            if (string.IsNullOrWhiteSpace(connectionString))
            {
                throw new InvalidOperationException(
                    "ConnectionStrings__DefaultConnection must be configured through a secure deployment secret.");
            }

            var aesKey = builder.Configuration["Protocol:AesKey"];
            if (string.IsNullOrWhiteSpace(aesKey))
            {
                throw new InvalidOperationException(
                    "Protocol__AesKey must be configured through a secure deployment secret.");
            }

            var tcpPort = builder.Configuration.GetValue<int?>("TcpServer:Port") ?? 502;
            if (tcpPort is < 1 or > 65535)
            {
                throw new InvalidOperationException("TcpServer:Port must be between 1 and 65535.");
            }
            var tcpMaxConnections = builder.Configuration.GetValue<int?>("TcpServer:MaxConnections") ?? 1000;
            if (tcpMaxConnections <= 0)
                throw new InvalidOperationException("TcpServer:MaxConnections must be greater than zero.");
            var tcpIdleTimeoutSeconds = builder.Configuration.GetValue<int?>("TcpServer:IdleTimeoutSeconds") ?? 300;
            if (tcpIdleTimeoutSeconds <= 0)
                throw new InvalidOperationException("TcpServer:IdleTimeoutSeconds must be greater than zero.");
            var tcpReadBufferBytes = builder.Configuration.GetValue<int?>("TcpServer:ReadBufferBytes") ?? 4096;
            if (tcpReadBufferBytes is < 256 or > 65536)
                throw new InvalidOperationException("TcpServer:ReadBufferBytes must be between 256 and 65536.");
            var maximumFrameLengthBytes = builder.Configuration.GetValue<int?>("Protocol:MaxFrameLengthBytes") ?? 4096;
            if (maximumFrameLengthBytes is < 256 or > ushort.MaxValue)
                throw new InvalidOperationException("Protocol:MaxFrameLengthBytes must be between 256 and 65535.");
            var tcpMaxBufferedBytes = builder.Configuration.GetValue<int?>("TcpServer:MaxBufferedBytes") ?? 65536;
            if (tcpMaxBufferedBytes < maximumFrameLengthBytes + tcpReadBufferBytes || tcpMaxBufferedBytes > 8 * 1024 * 1024)
                throw new InvalidOperationException("TcpServer:MaxBufferedBytes must fit MaxFrameLengthBytes plus ReadBufferBytes and be at most 8388608.");

            var apiKeyOptions = new List<ApiKeyOptions>();
            var apiKey = builder.Configuration["Api:ApiKey"];
            var authUsername = builder.Configuration["Auth:InitialUsername"];
            var authPassword = builder.Configuration["Auth:InitialPassword"];
            if (string.IsNullOrWhiteSpace(authUsername) || string.IsNullOrWhiteSpace(authPassword))
                throw new InvalidOperationException("Auth__InitialUsername and Auth__InitialPassword must be configured.");
            var loginScope = ReadApiCredentialScope(
                builder.Configuration, "Auth:InitialRole", "Auth:InitialTenantCode");
            var apiKeyScope = string.IsNullOrWhiteSpace(apiKey)
                ? null
                : ReadApiCredentialScope(builder.Configuration, "Api:Role", "Api:TenantCode");
            if (!string.IsNullOrWhiteSpace(apiKey))
                apiKeyOptions.Add(new ApiKeyOptions(apiKey, apiKeyScope!));
            var adminApiKey = builder.Configuration["Api:AdminApiKey"];
            if (!string.IsNullOrWhiteSpace(adminApiKey))
                apiKeyOptions.Add(new ApiKeyOptions(adminApiKey,
                    ApiCredentialScope.Create(WaterMeterServer.Domain.Models.ApiRole.SystemAdministrator, null)));
            var apiPort = builder.Configuration.GetValue<int?>("Api:Port") ?? 5080;
            if (apiPort is < 1 or > 65535)
                throw new InvalidOperationException("Api:Port must be between 1 and 65535.");
            var apiListen = builder.Configuration["Api:Listen"] ?? "http://127.0.0.1";
            var metricsEnabled = builder.Configuration.GetValue<bool>("Observability:MetricsEnabled");
            var metricsBearerToken = builder.Configuration["Observability:MetricsBearerToken"];
            if (metricsEnabled && string.IsNullOrWhiteSpace(metricsBearerToken))
                throw new InvalidOperationException(
                    "Observability__MetricsBearerToken must be configured when metrics are enabled.");
            if (metricsEnabled && System.Text.Encoding.UTF8.GetByteCount(metricsBearerToken!) < 32)
                throw new InvalidOperationException(
                    "Observability__MetricsBearerToken must contain at least 32 UTF-8 bytes when metrics are enabled.");
            builder.WebHost.UseUrls($"{apiListen}:{apiPort}");
            builder.Services.AddSingleton(new ApiAuthentication(authUsername, authPassword, loginScope));
            builder.Services.AddSingleton<IReadOnlyList<ApiKeyOptions>>(apiKeyOptions);
            var allowedOrigins = builder.Configuration
                .GetSection("Api:AllowedOrigins")
                .Get<string[]>() ?? Array.Empty<string>();
            if (allowedOrigins.Length == 0)
                throw new InvalidOperationException("Api__AllowedOrigins__0 must be configured.");
            builder.Services.AddCors(options =>
            {
                options.AddPolicy("WebClient", policy =>
                    policy.WithOrigins(allowedOrigins)
                        .AllowAnyHeader()
                        .AllowAnyMethod());
            });

            // 1. تنظیمات دیتابیس (اتصال لوکال به پورت فوروارد شده SSH)
            var dataSourceBuilder = new NpgsqlDataSourceBuilder(connectionString)
            {
                Name = "AriaSanjeshMDM"
            };
            dataSourceBuilder.UseNodaTime();
            var dataSource = dataSourceBuilder.Build();
            builder.Services.AddSingleton(dataSource);
            builder.Services.AddDbContext<WaterMeterDbContext>(options =>
                options.UseNpgsql(dataSource, o => o.UseNodaTime()));

            builder.Services.AddScoped<IDeviceRegistry, DeviceRegistry>();
            builder.Services.AddScoped<IFirmwareStorageService, PhysicalFirmwareStorageService>();
            builder.Services.AddScoped<CommandSubmissionService>();

            // 2. سرویس‌های یکتای لایه زیرساخت (Thread-Safe برای ۵۰۰۰ دستگاه)
            builder.Services.AddSingleton<ICryptoService>(_ => new AesCryptoService(aesKey));
            builder.Services.AddSingleton<ISessionManager, SessionManager>();
            builder.Services.AddSingleton<ITelemetryBuffer>(sp => new DurableTelemetryBuffer(
                builder.Configuration["Telemetry:SpoolPath"] ?? "/var/lib/water-meter/telemetry-spool",
                builder.Configuration.GetValue<long?>("Telemetry:MaxSpoolBytes") ?? 268435456,
                sp.GetRequiredService<ILogger<DurableTelemetryBuffer>>()));
            builder.Services.AddSingleton<IDurableTelemetryReportBuffer>(sp => new DurableTelemetryReportBuffer(
                Path.Combine(builder.Configuration["Telemetry:SpoolPath"] ?? "/var/lib/water-meter/telemetry-spool", "reports"),
                builder.Configuration.GetValue<long?>("Telemetry:MaxReportSpoolBytes") ?? 67108864,
                sp.GetRequiredService<ILogger<DurableTelemetryReportBuffer>>()));

            // 3. سرویس‌های لایه پروتکل
            builder.Services.AddSingleton(sp => new FrameParser(
                sp.GetRequiredService<ICryptoService>(),
                maximumFrameLengthBytes));
            builder.Services.AddSingleton<IProtocolBuilder, ProtocolBuilder>();

            // 4. سرویس‌های لایه اپلیکیشن
            builder.Services.AddSingleton<FrameDispatcher>();
            builder.Services.AddSingleton<LogQueue>();
            builder.Services.AddSingleton<SystemEventLogger>();
            builder.Services.AddSingleton<WaterUsageAggregationService>();
            builder.Services.AddSingleton<IDatabaseRetryDelay, SystemDatabaseRetryDelay>();
            // 5. ایجاد مستقیم سرور سوکت روی پورت ۸۰۸۰
            builder.Services.AddSingleton(sp =>
                new TcpServer(
                    tcpPort,
                    sp.GetRequiredService<FrameParser>(),
                    sp.GetRequiredService<FrameDispatcher>(),
                    sp.GetRequiredService<ILogger<TcpServer>>(),
                    sp.GetRequiredService<LogQueue>(),
                    sp.GetRequiredService<SystemEventLogger>(),
                    sp.GetRequiredService<ISessionManager>(),
                    tcpMaxConnections,
                    TimeSpan.FromSeconds(tcpIdleTimeoutSeconds),
                    tcpReadBufferBytes,
                    tcpMaxBufferedBytes,
                    sp.GetRequiredService<IServiceScopeFactory>()));

            // 6. پردازشگرهای پس‌زمینه (بدون تکرار و اورلپ)
            builder.Services.AddHostedService<ServerWorker>();
            builder.Services.AddHostedService<TelemetryBatchProcessor>();
            builder.Services.AddHostedService<DurableTelemetryReportProcessor>();
            builder.Services.AddHostedService<CommunicationLogWorker>();
            builder.Services.AddHostedService<DataRetentionWorker>();
            builder.Services.AddHostedService<CommandTimeoutWorker>();
        

            var host = builder.Build();
            host.UseDefaultFiles();
            host.UseStaticFiles();
            host.UseCors("WebClient");
            host.Use(async (context, next) =>
            {
                if (!context.Request.Path.StartsWithSegments("/metrics", StringComparison.OrdinalIgnoreCase))
                {
                    await next();
                    return;
                }

                if (!metricsEnabled)
                {
                    context.Response.StatusCode = StatusCodes.Status404NotFound;
                    return;
                }

                var authorization = context.Request.Headers.Authorization.ToString();
                var suppliedToken = authorization.StartsWith("Bearer ", StringComparison.OrdinalIgnoreCase)
                    ? authorization["Bearer ".Length..].Trim()
                    : string.Empty;
                var expectedHash = SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(metricsBearerToken!));
                var suppliedHash = SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(suppliedToken));
                if (!CryptographicOperations.FixedTimeEquals(suppliedHash, expectedHash))
                {
                    context.Response.StatusCode = StatusCodes.Status401Unauthorized;
                    return;
                }

                await next();
            });
            host.Use(async (context, next) =>
            {
                if (!context.Request.Path.StartsWithSegments("/api"))
                {
                    await next();
                    return;
                }

                if (HttpMethods.IsOptions(context.Request.Method))
                {
                    await next();
                    return;
                }

                if (context.Request.Path.StartsWithSegments("/api/auth/login") ||
                    context.Request.Path.StartsWithSegments("/api/v1/auth/login"))
                {
                    await next();
                    return;
                }

                var auth = context.RequestServices.GetRequiredService<ApiAuthentication>();
                ApiCredentialScope? credentialScope = null;
                if (context.Request.Headers.TryGetValue("Authorization", out var authorization) &&
                    authorization.ToString().StartsWith("Bearer ", StringComparison.OrdinalIgnoreCase))
                {
                    auth.TryGetTokenScope(authorization.ToString()["Bearer ".Length..].Trim(), out credentialScope);
                }
                if (credentialScope is null && context.Request.Headers.TryGetValue("X-Api-Key", out var supplied))
                {
                    byte[] suppliedBytes = System.Text.Encoding.UTF8.GetBytes(supplied.ToString());
                    foreach (ApiKeyOptions options in context.RequestServices
                        .GetRequiredService<IReadOnlyList<ApiKeyOptions>>())
                    {
                        if (CryptographicOperations.FixedTimeEquals(
                            suppliedBytes,
                            System.Text.Encoding.UTF8.GetBytes(options.Value)))
                        {
                            credentialScope = options.Scope;
                            break;
                        }
                    }
                }
                if (credentialScope is null)
                {
                    if (IsSensitiveApiMutation(context))
                        await ApiAccessContext.AuditSensitiveAuthorizationFailureAsync(
                            context,
                            context.RequestServices.GetRequiredService<SystemEventLogger>(),
                            null,
                            "authentication_required");
                    context.Response.StatusCode = StatusCodes.Status401Unauthorized;
                    return;
                }

                if (credentialScope.Role == WaterMeterServer.Domain.Models.ApiRole.TenantReader &&
                    !HttpMethods.IsGet(context.Request.Method) && !HttpMethods.IsHead(context.Request.Method))
                {
                    if (IsSensitiveApiMutation(context))
                        await ApiAccessContext.AuditSensitiveAuthorizationFailureAsync(
                            context,
                            context.RequestServices.GetRequiredService<SystemEventLogger>(),
                            credentialScope,
                            "role_read_only");
                    context.Response.StatusCode = StatusCodes.Status403Forbidden;
                    return;
                }

                using var authorizationScope = context.RequestServices.CreateScope();
                var db = authorizationScope.ServiceProvider.GetRequiredService<WaterMeterDbContext>();
                var resolvedScope = await ApiAccessContext.ResolveAsync(
                    db, credentialScope, context.RequestAborted);
                if (resolvedScope is null)
                {
                    if (IsSensitiveApiMutation(context))
                        await ApiAccessContext.AuditSensitiveAuthorizationFailureAsync(
                            context,
                            context.RequestServices.GetRequiredService<SystemEventLogger>(),
                            credentialScope,
                            "tenant_unavailable");
                    context.Response.StatusCode = StatusCodes.Status403Forbidden;
                    return;
                }

                ApiAccessContext.Set(context, resolvedScope);
                await next();
                if (IsSensitiveApiMutation(context) &&
                    context.Response.StatusCode is StatusCodes.Status400BadRequest or StatusCodes.Status409Conflict)
                {
                    await ApiAccessContext.AuditSensitiveRequestRejectionAsync(
                        context, context.RequestServices.GetRequiredService<SystemEventLogger>());
                }
            });
            host.MapPost("/api/auth/login", HandleLoginAsync);
            host.MapPost("/api/v1/auth/login", HandleLoginAsync);
            host.MapGet("/healthz", () => Results.Ok(new { status = "healthy" }));
            host.MapGet("/readyz", async (WaterMeterDbContext db, HttpContext request) =>
            {
                using var timeout = CancellationTokenSource.CreateLinkedTokenSource(request.RequestAborted);
                timeout.CancelAfter(TimeSpan.FromSeconds(2));
                try
                {
                    if (await db.Database.CanConnectAsync(timeout.Token))
                        return Results.Ok(new { status = "ready", dependency = "database" });
                }
                catch (Exception) when (!request.RequestAborted.IsCancellationRequested)
                {
                    // Do not expose connection details or credentials in the health response.
                }

                return Results.Json(
                    new { status = "not_ready", dependency = "database" },
                    statusCode: StatusCodes.Status503ServiceUnavailable);
            });
            if (metricsEnabled)
                host.MapMetrics();
            host.MapCommandRequestEndpoints();
            host.MapSmartCommandEndpoints();
            host.MapAuditEventEndpoints();

            using (var scope = host.Services.CreateScope())
            {
                var services = scope.ServiceProvider;
                try
                {
                    var context = services.GetRequiredService<WaterMeterDbContext>();
                    if (builder.Configuration.GetValue<bool>("Database:ApplyMigrationsOnStartup"))
                    {
                        await DatabaseMigrationSafety.EnsureInitialMigrationCanRunAsync(context);
                        await context.Database.MigrateAsync();
                    }
                    else
                    {
                        var logger = services.GetRequiredService<ILogger<Program>>();
                        logger.LogInformation(
                            "Database migrations were not applied at startup; set Database:ApplyMigrationsOnStartup=true to enable them.");
                    }
                }
                catch (Exception ex)
                {
                    var logger = services.GetRequiredService<ILogger<Program>>();
                    logger.LogError(ex, "An error occurred while creating the database.");
                    throw;
                }
            }


            await host.RunAsync();
            return 0;
        }

        private static bool IsSensitiveApiMutation(HttpContext context)
        {
            if (!HttpMethods.IsPost(context.Request.Method))
                return false;

            var path = context.Request.Path.Value;
            return path is not null &&
                (path.EndsWith("/commands", StringComparison.OrdinalIgnoreCase) ||
                 path.EndsWith("/requests", StringComparison.OrdinalIgnoreCase) ||
                 path.EndsWith("/firmware", StringComparison.OrdinalIgnoreCase));
        }

        private static async Task<int> CheckHealthAsync()
        {
            var port = int.TryParse(Environment.GetEnvironmentVariable("Api__Port"), out var configuredPort)
                ? configuredPort
                : 5080;
            using var client = new HttpClient { Timeout = TimeSpan.FromSeconds(2) };
            try
            {
                using var response = await client.GetAsync($"http://127.0.0.1:{port}/healthz");
                return response.IsSuccessStatusCode ? 0 : 1;
            }
            catch (HttpRequestException)
            {
                return 1;
            }
            catch (TaskCanceledException)
            {
                return 1;
            }
        }

        private static ApiCredentialScope ReadApiCredentialScope(
            IConfiguration configuration,
            string roleKey,
            string tenantCodeKey)
        {
            var roleName = configuration[roleKey] ?? "TenantOperator";
            if (!Enum.TryParse<WaterMeterServer.Domain.Models.ApiRole>(roleName, true, out var role) ||
                !Enum.IsDefined(role))
                throw new InvalidOperationException($"{roleKey} must be TenantReader, TenantOperator, or SystemAdministrator.");

            try
            {
                return ApiCredentialScope.Create(role, configuration[tenantCodeKey]);
            }
            catch (ArgumentException ex)
            {
                throw new InvalidOperationException(
                    $"{tenantCodeKey} must identify one active tenant unless the configured role is SystemAdministrator.", ex);
            }
        }

        private static async Task<IResult> HandleLoginAsync(
            LoginRequest request,
            ApiAuthentication authentication,
            HttpContext context,
            SystemEventLogger eventLogger)
        {
            if (!authentication.ValidateCredentials(request.Username, request.Password))
            {
                await ApiAccessContext.AuditAuthenticationEventAsync(
                    context, eventLogger, "denied", scope: null);
                return Results.Unauthorized();
            }

            LoginResponse response = authentication.IssueToken();
            await ApiAccessContext.AuditAuthenticationEventAsync(
                context,
                eventLogger,
                "succeeded",
                new ApiCredentialScope(response.Role, response.TenantCode));
            return Results.Ok(response);
        }

        private sealed record ApiKeyOptions(string Value, ApiCredentialScope Scope);
    }
}
