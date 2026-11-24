using Microsoft.EntityFrameworkCore;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.RateLimiting;
using Microsoft.Extensions.Logging;
using Npgsql;
using Prometheus;
using System.Security.Cryptography;
using System.Threading.RateLimiting;
using WaterMeterServer.Application.BackgroundWorkers;
using WaterMeterServer.Application.Dispatchers;
using WaterMeterServer.Application.Services;
using WaterMeterServer.Domain.Interfaces;
using WaterMeterServer.Domain.Models;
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
            var protocolProfileCode = builder.Configuration["Protocol:ProfileCode"] ??
                IranianElectromagneticV03Adapter.ProfileCode;
            if (string.IsNullOrWhiteSpace(protocolProfileCode))
                throw new InvalidOperationException("Protocol:ProfileCode must not be empty.");
            var tcpMaxBufferedBytes = builder.Configuration.GetValue<int?>("TcpServer:MaxBufferedBytes") ?? 65536;
            if (tcpMaxBufferedBytes < maximumFrameLengthBytes + tcpReadBufferBytes || tcpMaxBufferedBytes > 8 * 1024 * 1024)
                throw new InvalidOperationException("TcpServer:MaxBufferedBytes must fit MaxFrameLengthBytes plus ReadBufferBytes and be at most 8388608.");

            var apiKeyOptions = new List<ApiKeyOptions>();
            var apiKey = builder.Configuration["Api:ApiKey"];
            var authUsername = builder.Configuration["Auth:InitialUsername"];
            var authPassword = builder.Configuration["Auth:InitialPassword"];
            if (string.IsNullOrWhiteSpace(authUsername) || string.IsNullOrWhiteSpace(authPassword))
                throw new InvalidOperationException("Auth__InitialUsername and Auth__InitialPassword must be configured.");
            if (authPassword.Length is < 12 or > 256)
                throw new InvalidOperationException("Auth__InitialPassword must contain between 12 and 256 characters.");
            var loginScope = ReadApiCredentialScope(
                builder.Configuration, "Auth:InitialRole", "Auth:InitialTenantCode", "SystemAdministrator");
            var apiKeyScope = string.IsNullOrWhiteSpace(apiKey)
                ? null
                : ReadApiCredentialScope(builder.Configuration, "Api:Role", "Api:TenantCode");
            if (!string.IsNullOrWhiteSpace(apiKey))
                apiKeyOptions.Add(new ApiKeyOptions(apiKey, apiKeyScope!));
            var adminApiKey = builder.Configuration["Api:AdminApiKey"];
            if (!string.IsNullOrWhiteSpace(adminApiKey))
                apiKeyOptions.Add(new ApiKeyOptions(adminApiKey,
                    ApiCredentialScope.Create(WaterMeterServer.Domain.Models.ApiRole.SystemAdministrator, null)));
            if (loginScope.Role != WaterMeterServer.Domain.Models.ApiRole.SystemAdministrator &&
                string.IsNullOrWhiteSpace(adminApiKey))
                throw new InvalidOperationException(
                    "Configure Auth__InitialRole=SystemAdministrator or provide Api__AdminApiKey so a system administrator can manage users.");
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
                        .AllowAnyMethod()
                        .WithExposedHeaders("X-Total-Count"));
            });
            builder.Services.AddRateLimiter(options =>
            {
                options.RejectionStatusCode = StatusCodes.Status429TooManyRequests;
                int loginPermitLimit = builder.Configuration.GetValue<int?>("Api:LoginRateLimitPermitLimit") ?? 10;
                if (loginPermitLimit is < 1 or > 1000)
                    throw new InvalidOperationException("Api:LoginRateLimitPermitLimit must be between 1 and 1000.");
                options.AddPolicy("api-login", context =>
                    RateLimitPartition.GetFixedWindowLimiter(
                        context.Connection.RemoteIpAddress?.ToString() ?? "unknown",
                        _ => new FixedWindowRateLimiterOptions
                        {
                            PermitLimit = loginPermitLimit,
                            Window = TimeSpan.FromMinutes(5),
                            QueueLimit = 0,
                            AutoReplenishment = true
                        }));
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
            builder.Services.AddSingleton<ProtocolBuilder>();
            builder.Services.AddSingleton<IMeterProtocolAdapter, IranianElectromagneticV03Adapter>();
            builder.Services.AddSingleton<IMeterProtocolAdapterRegistry, MeterProtocolAdapterRegistry>();
            builder.Services.AddSingleton<IProtocolBuilder>(sp => sp
                .GetRequiredService<IMeterProtocolAdapterRegistry>()
                .GetRequired(protocolProfileCode).FrameBuilder);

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
                    sp.GetRequiredService<IMeterProtocolAdapterRegistry>()
                        .GetRequired(protocolProfileCode).FrameParser,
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
            host.UseMiddleware<WorkerService.Api.ApiV2ProblemDetailsMiddleware>();
            host.UseRateLimiter();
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

                if (HttpMethods.IsOptions(context.Request.Method) ||
                    context.GetEndpoint()?.Metadata.GetMetadata<Microsoft.AspNetCore.Authorization.IAllowAnonymous>() is not null)
                {
                    await next();
                    return;
                }

                if (context.Request.Path.StartsWithSegments("/api/auth/login") ||
                    context.Request.Path.StartsWithSegments("/api/v1/auth/login") ||
                    context.Request.Path.StartsWithSegments("/api/v2/auth/login") ||
                    context.Request.Path.StartsWithSegments("/api/auth/register") ||
                    context.Request.Path.StartsWithSegments("/api/v1/auth/register") ||
                    context.Request.Path.StartsWithSegments("/api/v2/auth/register"))
                {
                    await next();
                    return;
                }

                var auth = context.RequestServices.GetRequiredService<ApiAuthentication>();
                ApiCredentialScope? credentialScope = null;
                bool mustChangePassword = false;
                using var authorizationScope = context.RequestServices.CreateScope();
                var db = authorizationScope.ServiceProvider.GetRequiredService<WaterMeterDbContext>();
                if (context.Request.Headers.TryGetValue("Authorization", out var authorization) &&
                    authorization.ToString().StartsWith("Bearer ", StringComparison.OrdinalIgnoreCase))
                {
                    var token = authorization.ToString()["Bearer ".Length..].Trim();
                    if (token.Length <= 128)
                    {
                        string tokenHash = ApiAuthentication.HashAccessToken(token);
                        var session = await db.ApiUserSessions.AsNoTracking()
                            .Include(item => item.User)
                            .ThenInclude(user => user.Tenant)
                            .Include(item => item.User)
                            .ThenInclude(user => user.RoleDefinition)
                            .SingleOrDefaultAsync(item => item.TokenHash == tokenHash &&
                                item.RevokedAt == null && item.ExpiresAt > DateTime.UtcNow,
                                context.RequestAborted);
                        if (session is not null && session.User.IsActive && !session.User.IsPendingReview &&
                            !session.User.IsArchived && Enum.IsDefined(session.User.Role) &&
                            (session.User.Role == WaterMeterServer.Domain.Models.ApiRole.SystemAdministrator ||
                             session.User.Tenant is not null))
                        {
                            mustChangePassword = session.User.MustChangePassword;
                            credentialScope = ApiCredentialScope.Create(
                                session.User.Role, session.User.Tenant?.Code, session.UserId,
                                session.User.RoleDefinition?.Code,
                                session.User.RoleDefinition?.Permissions.ToHashSet(StringComparer.OrdinalIgnoreCase));
                        }
                    }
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

                var isOwnAuthenticationAction =
                    context.Request.Path.Value?.EndsWith("/auth/logout", StringComparison.OrdinalIgnoreCase) == true ||
                    context.Request.Path.Value?.EndsWith("/auth/password", StringComparison.OrdinalIgnoreCase) == true;
                var currentPath = context.Request.Path.Value ?? string.Empty;
                bool isPasswordChange = currentPath.EndsWith("/auth/password", StringComparison.OrdinalIgnoreCase);
                bool isOwnIdentityRead = currentPath.EndsWith("/auth/me", StringComparison.OrdinalIgnoreCase);
                bool isLogout = currentPath.EndsWith("/auth/logout", StringComparison.OrdinalIgnoreCase);
                if (mustChangePassword && !isPasswordChange && !isOwnIdentityRead && !isLogout)
                {
                    context.Response.StatusCode = StatusCodes.Status403Forbidden;
                    await context.Response.WriteAsJsonAsync(new
                    {
                        code = "password_change_required",
                        message = "برای ادامهٔ کار، ابتدا گذرواژهٔ اولیه را تغییر دهید."
                    }, context.RequestAborted);
                    return;
                }
                if (credentialScope.Role == WaterMeterServer.Domain.Models.ApiRole.TenantReader &&
                    !HttpMethods.IsGet(context.Request.Method) && !HttpMethods.IsHead(context.Request.Method) &&
                    !isOwnAuthenticationAction && !HasMutationPermission(context, credentialScope.Permissions))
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

                long? activeOperatingUnitId = null;
                if (context.Request.Headers.TryGetValue("X-Operating-Unit-Id", out var activeUnitHeader))
                {
                    if (!long.TryParse(activeUnitHeader.ToString(), out var parsedUnitId) || parsedUnitId <= 0)
                    {
                        context.Response.StatusCode = StatusCodes.Status400BadRequest;
                        return;
                    }
                    activeOperatingUnitId = parsedUnitId;
                }

                string? selectedTenantCode = null;
                if (context.Request.Headers.TryGetValue("X-Tenant-Code", out var tenantHeader))
                {
                    selectedTenantCode = tenantHeader.ToString().Trim();
                    if (selectedTenantCode.Length is 0 or > 128)
                    {
                        context.Response.StatusCode = StatusCodes.Status400BadRequest;
                        return;
                    }
                }

                var resolvedScope = await ApiAccessContext.ResolveAsync(
                    db, credentialScope, context.RequestAborted, activeOperatingUnitId, selectedTenantCode);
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
                var requestPath = context.Request.Path.Value ?? string.Empty;
                var normalizedRequestPath = requestPath.TrimEnd('/');
                bool readsOwnIdentity = requestPath.EndsWith("/auth/me", StringComparison.OrdinalIgnoreCase);
                bool readsRoleCatalog = requestPath.EndsWith("/roles", StringComparison.OrdinalIgnoreCase) ||
                    requestPath.EndsWith("/permissions", StringComparison.OrdinalIgnoreCase);
                bool readsManagedUsers = resolvedScope.HasPermission("users.manage") &&
                    (normalizedRequestPath.Equals("/api/users", StringComparison.OrdinalIgnoreCase) ||
                     normalizedRequestPath.Equals("/api/v1/users", StringComparison.OrdinalIgnoreCase) ||
                     normalizedRequestPath.Equals("/api/v2/users", StringComparison.OrdinalIgnoreCase) ||
                     normalizedRequestPath.Equals("/api/v2/users/summary", StringComparison.OrdinalIgnoreCase));
                if ((HttpMethods.IsGet(context.Request.Method) || HttpMethods.IsHead(context.Request.Method)) &&
                    !readsOwnIdentity && !readsRoleCatalog && !readsManagedUsers &&
                    !resolvedScope.HasPermission("data.read"))
                {
                    context.Response.StatusCode = StatusCodes.Status403Forbidden;
                    return;
                }
                if (!HttpMethods.IsGet(context.Request.Method) && !HttpMethods.IsHead(context.Request.Method) &&
                    !isOwnAuthenticationAction && !HasMutationPermission(context, resolvedScope.Permissions))
                {
                    if (IsSensitiveApiMutation(context))
                        await ApiAccessContext.AuditSensitiveAuthorizationFailureAsync(
                            context,
                            context.RequestServices.GetRequiredService<SystemEventLogger>(),
                            credentialScope,
                            "permission_missing");
                    context.Response.StatusCode = StatusCodes.Status403Forbidden;
                    return;
                }
                await next();
                if (IsSensitiveApiMutation(context) &&
                    context.Response.StatusCode is StatusCodes.Status400BadRequest or
                        StatusCodes.Status403Forbidden or StatusCodes.Status409Conflict)
                {
                    await ApiAccessContext.AuditSensitiveRequestRejectionAsync(
                        context, context.RequestServices.GetRequiredService<SystemEventLogger>());
                }
            });
            host.MapPost("/api/auth/login", HandleLoginAsync).RequireRateLimiting("api-login");
            host.MapPost("/api/v1/auth/login", HandleLoginAsync).RequireRateLimiting("api-login");
            host.MapPost("/api/v2/auth/login", HandleLoginAsync).RequireRateLimiting("api-login");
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
            host.MapUserEndpoints();
            host.MapTenantEndpoints();
            host.MapRoleDefinitionEndpoints();
            host.MapOperatingUnitEndpoints();
            host.MapLocationEndpoints();
            host.MapSubscriberEndpoints();
            host.MapMeterEndpoints();
            host.MapMeterMonitoringEndpoints();
            host.MapAlertEndpoints();
            host.MapDashboardEndpoints();
            host.MapOperationHistoryEndpoints();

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
            if (HttpMethods.IsOptions(context.Request.Method))
                return false;

            var path = context.Request.Path.Value;
            if (path is null) return false;
            return path.Contains("/users", StringComparison.OrdinalIgnoreCase) ||
                path.EndsWith("/auth/register", StringComparison.OrdinalIgnoreCase) ||
                path.EndsWith("/auth/profile", StringComparison.OrdinalIgnoreCase) ||
                path.EndsWith("/auth/password", StringComparison.OrdinalIgnoreCase) ||
                path.EndsWith("/auth/logout", StringComparison.OrdinalIgnoreCase) ||
                (HttpMethods.IsPost(context.Request.Method) &&
                 (path.EndsWith("/commands", StringComparison.OrdinalIgnoreCase) ||
                  path.EndsWith("/requests", StringComparison.OrdinalIgnoreCase) ||
                  path.EndsWith("/firmware", StringComparison.OrdinalIgnoreCase)));
        }

        private static bool HasMutationPermission(HttpContext context, IReadOnlySet<string>? permissions)
            => WaterMeterServer.Domain.Models.ApiPermissionPolicy.AllowsMutation(
                context.Request.Path.Value, permissions);

        private static string GetBootstrapRoleCode(WaterMeterServer.Domain.Models.ApiRole role) => role switch
        {
            WaterMeterServer.Domain.Models.ApiRole.SystemAdministrator => "admin",
            WaterMeterServer.Domain.Models.ApiRole.TenantOperator => "technician",
            WaterMeterServer.Domain.Models.ApiRole.TenantReader => "customer",
            _ => throw new ArgumentOutOfRangeException(nameof(role))
        };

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
            string tenantCodeKey,
            string defaultRole = "TenantOperator")
        {
            var roleName = configuration[roleKey] ?? defaultRole;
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

        private static string? NormalizeLoginDigits(string value)
        {
            if (string.IsNullOrEmpty(value)) return null;
            var normalized = new char[value.Length];
            for (int index = 0; index < value.Length; index++)
            {
                char character = value[index];
                if (character is >= '\u06F0' and <= '\u06F9')
                    normalized[index] = (char)('0' + character - '\u06F0');
                else if (character is >= '\u0660' and <= '\u0669')
                    normalized[index] = (char)('0' + character - '\u0660');
                else if (char.IsAsciiDigit(character))
                    normalized[index] = character;
                else
                    return null;
            }
            return new string(normalized);
        }

        private static async Task<IResult> HandleLoginAsync(
            LoginRequest request,
            ApiAuthentication authentication,
            HttpContext context,
            WaterMeterDbContext db,
            SystemEventLogger eventLogger)
        {
            string identifier = request.Identifier?.Trim() is { Length: > 0 } suppliedIdentifier
                ? suppliedIdentifier
                : request.Username?.Trim() ?? string.Empty;
            string password = request.Password ?? string.Empty;
            if (identifier.Length == 0 || password.Length == 0)
            {
                await ApiAccessContext.AuditAuthenticationEventAsync(
                    context, eventLogger, "denied", scope: null);
                return Results.Unauthorized();
            }

            var normalizedUsername = ApiAuthentication.NormalizeUsername(identifier);
            var normalizedDigits = NormalizeLoginDigits(identifier);
            var matchingUsers = await db.ApiUsers
                .Where(item => item.NormalizedUsername == normalizedUsername ||
                    (normalizedDigits != null &&
                        (item.NationalId == normalizedDigits || item.MobilePhone == normalizedDigits)))
                .Take(2)
                .ToListAsync(context.RequestAborted);
            var user = matchingUsers.Count == 1 ? matchingUsers[0] : null;
            if (user is not null)
            {
                await db.Entry(user).Reference(item => item.Tenant).LoadAsync(context.RequestAborted);
                await db.Entry(user).Reference(item => item.RoleDefinition).LoadAsync(context.RequestAborted);
            }

            if (matchingUsers.Count == 0 && authentication.ValidateBootstrapCredentials(identifier, password))
            {
                ApiAccessScope? bootstrapScope = null;
                if (authentication.BootstrapScope.Role == WaterMeterServer.Domain.Models.ApiRole.SystemAdministrator)
                    bootstrapScope = new ApiAccessScope(authentication.BootstrapScope.Role, null);
                else
                    bootstrapScope = await ApiAccessContext.ResolveAsync(
                        db, authentication.BootstrapScope, context.RequestAborted);

                if (bootstrapScope is not null)
                {
                    var bootstrapRoleDefinition = await db.RoleDefinitions.SingleOrDefaultAsync(
                        role => role.Code == GetBootstrapRoleCode(authentication.BootstrapScope.Role),
                        context.RequestAborted);
                    user = new WaterMeterServer.Domain.Entities.ApiUser
                    {
                        Username = identifier,
                        NormalizedUsername = normalizedUsername,
                        PasswordHash = string.Empty,
                        Role = bootstrapScope.Role,
                        RoleDefinitionId = bootstrapRoleDefinition?.Id,
                        RoleDefinition = bootstrapRoleDefinition,
                        TenantId = bootstrapScope.TenantId,
                        Tenant = bootstrapScope.TenantId is long tenantId
                            ? await db.Tenants.SingleOrDefaultAsync(
                                tenant => tenant.Id == tenantId, context.RequestAborted)
                            : null,
                        IsActive = true,
                        CreatedAt = DateTime.UtcNow,
                        UpdatedAt = DateTime.UtcNow
                    };
                    user.PasswordHash = authentication.HashPassword(user, password);
                    db.ApiUsers.Add(user);
                    try
                    {
                        await db.SaveChangesAsync(context.RequestAborted);
                    }
                    catch (DbUpdateException exception) when (
                        exception.InnerException is PostgresException
                        {
                            SqlState: PostgresErrorCodes.UniqueViolation
                        })
                    {
                        db.Entry(user).State = EntityState.Detached;
                        user = await db.ApiUsers.Include(item => item.Tenant)
                            .SingleOrDefaultAsync(item => item.NormalizedUsername == normalizedUsername,
                                context.RequestAborted);
                    }
                }
            }

            if (user is not null && user.RoleDefinitionId is null &&
                authentication.ValidateBootstrapCredentials(identifier, password))
            {
                var bootstrapRoleDefinition = await db.RoleDefinitions.SingleOrDefaultAsync(
                    role => role.Code == GetBootstrapRoleCode(authentication.BootstrapScope.Role),
                    context.RequestAborted);
                if (bootstrapRoleDefinition is not null)
                {
                    user.RoleDefinitionId = bootstrapRoleDefinition.Id;
                    user.RoleDefinition = bootstrapRoleDefinition;
                }
            }

            if (matchingUsers.Count > 1 || user is null || !user.IsActive || user.IsPendingReview || user.IsArchived)
            {
                await ApiAccessContext.AuditAuthenticationEventAsync(
                    context, eventLogger, "denied", scope: null);
                return Results.Unauthorized();
            }

            var verification = authentication.VerifyPassword(user, password);
            if (verification == PasswordVerificationResult.Failed)
            {
                await ApiAccessContext.AuditAuthenticationEventAsync(
                    context, eventLogger, "denied", scope: null);
                return Results.Unauthorized();
            }

            ApiCredentialScope userCredential;
            try
            {
                userCredential = ApiCredentialScope.Create(user.Role, user.Tenant?.Code, user.Id);
            }
            catch (ArgumentException)
            {
                await ApiAccessContext.AuditAuthenticationEventAsync(
                    context, eventLogger, "denied", scope: null);
                return Results.Unauthorized();
            }
            var resolvedUserScope = await ApiAccessContext.ResolveAsync(db, userCredential, context.RequestAborted);
            if (resolvedUserScope is null)
            {
                await ApiAccessContext.AuditAuthenticationEventAsync(
                    context, eventLogger, "denied", scope: null);
                return Results.Unauthorized();
            }

            if (verification == PasswordVerificationResult.SuccessRehashNeeded)
                user.PasswordHash = authentication.HashPassword(user, password);
            user.LastLoginAt = DateTime.UtcNow;
            user.UpdatedAt = DateTime.UtcNow;
            var issued = authentication.CreateAccessToken();
            db.ApiUserSessions.Add(new WaterMeterServer.Domain.Entities.ApiUserSession
            {
                UserId = user.Id,
                TokenHash = ApiAuthentication.HashAccessToken(issued.Token),
                CreatedAt = DateTime.UtcNow,
                ExpiresAt = issued.ExpiresAt.UtcDateTime
            });
            await db.SaveChangesAsync(context.RequestAborted);
            var response = new LoginResponse(
                issued.Token, issued.ExpiresAt, user.RoleDefinition?.Code ?? user.Role.ToString(),
                user.Role == WaterMeterServer.Domain.Models.ApiRole.SystemAdministrator ? null : user.Tenant?.Code,
                user.MustChangePassword);
            await ApiAccessContext.AuditAuthenticationEventAsync(
                context,
                eventLogger,
                "succeeded",
                new ApiCredentialScope(user.Role, response.TenantCode));
            return Results.Ok(response);
        }

        private sealed record ApiKeyOptions(string Value, ApiCredentialScope Scope);
    }
}
