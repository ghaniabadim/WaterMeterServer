using Microsoft.EntityFrameworkCore;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.RateLimiting;
using Microsoft.Extensions.Logging;
using Npgsql;
using Prometheus;
using System.Threading.RateLimiting;
using WaterMeterServer.Application.BackgroundWorkers;
using WaterMeterServer.Application.Abstractions;
using WaterMeterServer.Application.Dispatchers;
using WaterMeterServer.Application.Services;
using WaterMeterServer.Configuration;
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
using WaterMeterServer.WebApi;

namespace WorkerService
{
    public class Program
    {
        public static async Task<int> Main(string[] args)
        {
            if (args is ["--healthcheck"])
                return await CheckHealthAsync();

            var builder = WebApplication.CreateBuilder(args);
            var retentionOptions = ConfigurationReader.ReadSection<RetentionOptions>(
                builder.Configuration, "Retention");
            retentionOptions.Validate();
            builder.Services.AddSingleton(retentionOptions);

            var databaseOptions = DatabaseRuntimeOptions.Read(builder.Configuration);
            var connectionString = databaseOptions.ConnectionString;

            var gatewayOptions = GatewayRuntimeOptions.Read(
                builder.Configuration,
                IranianElectromagneticV03Adapter.ProfileCode);
            var telemetrySpoolOptions = TelemetrySpoolOptions.Read(builder.Configuration);

            var apiBindingOptions = ApiBindingOptions.Read(builder.Configuration);
            builder.Services.AddSingleton(apiBindingOptions);
            builder.WebHost.UseUrls($"{apiBindingOptions.ListenAddress}:{apiBindingOptions.Port}");
            ApiAuthenticationModule.AddAuthentication(builder.Services, builder.Configuration);
            var apiTrafficOptions = ApiTrafficOptions.Read(builder.Configuration);
            builder.Services.AddCors(options =>
            {
                options.AddPolicy("WebClient", policy =>
                    policy.WithOrigins(apiTrafficOptions.AllowedOrigins.ToArray())
                        .AllowAnyHeader()
                        .AllowAnyMethod()
                        .WithExposedHeaders("X-Total-Count"));
            });
            builder.Services.AddRateLimiter(options =>
            {
                options.RejectionStatusCode = StatusCodes.Status429TooManyRequests;
                options.AddPolicy("api-login", context =>
                    RateLimitPartition.GetFixedWindowLimiter(
                        context.Connection.RemoteIpAddress?.ToString() ?? "unknown",
                        _ => new FixedWindowRateLimiterOptions
                        {
                            PermitLimit = apiTrafficOptions.LoginRateLimitPermitLimit,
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
            builder.Services.AddScoped<IApiAuditWriter, ApiAuditWriter>();
            builder.Services.AddScoped<IApiAccessResolver, ApiAccessResolver>();
            builder.Services.AddScoped<IApiSessionValidator, ApiSessionValidator>();
            builder.Services.AddScoped<ITenantRepository, TenantRepository>();
            builder.Services.AddScoped<ITenantDirectory, WaterMeterServer.Application.Services.TenantDirectory>();
            builder.Services.AddScoped<IApiAuditEventReader, ApiAuditEventReader>();
            builder.Services.AddScoped<IApiAuditEventQuery, ApiAuditEventQuery>();
            builder.Services.AddScoped<IFirmwareStorageService, PhysicalFirmwareStorageService>();
            builder.Services.AddScoped<CommandSubmissionService>();

            // 2. سرویس‌های یکتای لایه زیرساخت (Thread-Safe برای ۵۰۰۰ دستگاه)
            builder.Services.AddSingleton<ICryptoService>(_ => new AesCryptoService(gatewayOptions.AesKey));
            builder.Services.AddSingleton<ISessionManager, SessionManager>();
            builder.Services.AddSingleton<ITelemetryBuffer>(sp => new DurableTelemetryBuffer(
                telemetrySpoolOptions.SpoolPath,
                telemetrySpoolOptions.MaxSpoolBytes,
                sp.GetRequiredService<ILogger<DurableTelemetryBuffer>>()));
            builder.Services.AddSingleton<IDurableTelemetryReportBuffer>(sp => new DurableTelemetryReportBuffer(
                Path.Combine(telemetrySpoolOptions.SpoolPath, "reports"),
                telemetrySpoolOptions.MaxReportSpoolBytes,
                sp.GetRequiredService<ILogger<DurableTelemetryReportBuffer>>()));

            // 3. سرویس‌های لایه پروتکل
            builder.Services.AddSingleton(sp => new FrameParser(
                sp.GetRequiredService<ICryptoService>(),
                gatewayOptions.MaxFrameLengthBytes));
            builder.Services.AddSingleton<ProtocolBuilder>();
            builder.Services.AddSingleton<IMeterProtocolAdapter, IranianElectromagneticV03Adapter>();
            builder.Services.AddSingleton<IMeterProtocolAdapterRegistry, MeterProtocolAdapterRegistry>();
            builder.Services.AddSingleton<IMeterHandshakeHandler, MeterHandshakeHandler>();
            builder.Services.AddSingleton<IProtocolBuilder>(sp => sp
                .GetRequiredService<IMeterProtocolAdapterRegistry>()
                .GetRequired(gatewayOptions.ProfileCode).FrameBuilder);

            // 4. سرویس‌های لایه اپلیکیشن
            builder.Services.AddSingleton<FrameDispatcher>();
            builder.Services.AddSingleton<IFrameProcessor>(sp => sp.GetRequiredService<FrameDispatcher>());
            builder.Services.AddSingleton<LogQueue>();
            builder.Services.AddSingleton<SystemEventLogger>();
            builder.Services.AddSingleton<ISystemEventLogger>(sp => sp.GetRequiredService<SystemEventLogger>());
            builder.Services.AddSingleton<WaterUsageAggregationService>();
            builder.Services.AddSingleton<IDatabaseRetryDelay, SystemDatabaseRetryDelay>();
            builder.Services.AddSingleton<ICommandAttemptFinalizer, CommandAttemptFinalizer>();
            // 5. ایجاد مستقیم سرور سوکت روی پورت ۸۰۸۰
            builder.Services.AddSingleton(sp =>
                new TcpServer(
                    gatewayOptions.TcpPort,
                    sp.GetRequiredService<IMeterProtocolAdapterRegistry>()
                        .GetRequired(gatewayOptions.ProfileCode).FrameParser,
                    sp.GetRequiredService<IFrameProcessor>(),
                    sp.GetRequiredService<ILogger<TcpServer>>(),
                    sp.GetRequiredService<LogQueue>(),
                    sp.GetRequiredService<SystemEventLogger>(),
                    sp.GetRequiredService<ISessionManager>(),
                    gatewayOptions.MaxConnections,
                    TimeSpan.FromSeconds(gatewayOptions.IdleTimeoutSeconds),
                    gatewayOptions.ReadBufferBytes,
                    gatewayOptions.MaxBufferedBytes,
                    sp.GetRequiredService<ICommandAttemptFinalizer>()));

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
            host.UseRouting();
            host.UseCors("WebClient");
            host.UseMiddleware<ApiV2ProblemDetailsMiddleware>();
            host.UseRateLimiter();
            host.UseMiddleware<MetricsAccessMiddleware>();
            host.UseMiddleware<ApiAuthenticationMiddleware>();
            LoginEndpoints.Map(host);
            host.MapHealthEndpoints();
            if (apiBindingOptions.MetricsEnabled)
                host.MapMetrics();
            host.MapWaterMeterApi();

            using (var scope = host.Services.CreateScope())
            {
                var services = scope.ServiceProvider;
                try
                {
                    var context = services.GetRequiredService<WaterMeterDbContext>();
                    if (databaseOptions.ApplyMigrationsOnStartup)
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


    }
}
