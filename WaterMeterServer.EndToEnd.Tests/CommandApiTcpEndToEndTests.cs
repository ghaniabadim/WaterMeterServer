using System.Buffers;
using System.Buffers.Binary;
using System.Net;
using System.Net.Sockets;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using NodaTime;
using Npgsql;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using WaterMeterServer.Application.Dispatchers;
using WaterMeterServer.Domain.Interfaces;
using WaterMeterServer.Domain.Constants;
using WaterMeterServer.Domain.Entities;
using WaterMeterServer.Domain.Models;
using WaterMeterServer.Infrastructure.Persistence;
using WaterMeterServer.Infrastructure.Buffering;
using WaterMeterServer.Infrastructure.Logging;
using WaterMeterServer.Infrastructure.Security;
using WaterMeterServer.Infrastructure.Services;
using WaterMeterServer.Infrastructure.Stores;
using WaterMeterServer.Networking;
using WaterMeterServer.Protocol;
using WaterMeterServer.FotaSimulator;

namespace WaterMeterServer.EndToEnd.Tests;

public sealed class CommandApiTcpEndToEndTests
{
    private const string HandshakeHex = "680500003A01017EDFFC051800D1BA253D8199ABB21EDC11CD2B2D8E03FBB8F45B7815CA66C7077E28404F0B9FA99503CEE6EE31696BDAE34416";

    [Fact]
    public async Task PeriodicReportFlowsFromTcpThroughPostgresToTelemetryApi()
    {
        var connectionString = RequiredEnvironment("TEST_DATABASE_CONNECTION_STRING");
        var httpBase = RequiredEnvironment("TEST_WORKER_HTTP_BASE_URL");
        var tcpHost = RequiredEnvironment("TEST_WORKER_TCP_HOST");
        var tcpPort = int.Parse(RequiredEnvironment("TEST_WORKER_TCP_PORT"));
        var aesKey = RequiredEnvironment("TEST_WORKER_AES_KEY");
        var adminApiKey = RequiredEnvironment("TEST_WORKER_ADMIN_API_KEY");
        ValidateTestDatabase(connectionString, aesKey);

        var meterId = Random.Shared.NextInt64(100_000_000_000, 999_999_999_999).ToString();
        var crypto = new AesCryptoService(aesKey);
        var parser = new FrameParser(crypto);
        var options = new DbContextOptionsBuilder<WaterMeterDbContext>()
            .UseNpgsql(connectionString, db => db.UseNodaTime())
            .Options;
        long deviceId;
        await using (var seed = new WaterMeterDbContext(options))
        {
            await seed.Database.MigrateAsync();
            var device = new Device { SerialNumber = meterId, Status = (short)DeviceStatus.Active };
            seed.Devices.Add(device);
            await seed.SaveChangesAsync();
            deviceId = device.Id;
        }

        using var http = new HttpClient { BaseAddress = new Uri(httpBase) };
        http.DefaultRequestHeaders.Add("X-Api-Key", adminApiKey);
        using var tcp = new TcpClient();
        try
        {
            await tcp.ConnectAsync(tcpHost, tcpPort);
            var stream = tcp.GetStream();
            await stream.WriteAsync(BuildHandshakeFrame(crypto, meterId));
            var handshake = ParseSingleFrame(parser, await ReadFrameAsync(stream));
            var sessionId = BinaryPrimitives.ReadUInt32BigEndian(handshake.DecryptedData.AsSpan(22, 4));
            Assert.NotEqual(0u, sessionId);

            const double expectedLiters = 0x0102030405 * 10d;
            await stream.WriteAsync(BuildTelemetryReport(crypto, sessionId, mid: 1, frameNumber: 1,
                currentPeriodAllowedRaw: 0x0102030405));
            var acknowledgement = ParseSingleFrame(parser, await ReadFrameAsync(stream));
            Assert.Equal(sessionId, acknowledgement.SessionId);

            var deadline = DateTime.UtcNow.AddSeconds(15);
            TelemetryRecord? stored = null;
            while (DateTime.UtcNow < deadline)
            {
                await using var poll = new WaterMeterDbContext(options);
                stored = await poll.TelemetryRecords.SingleOrDefaultAsync(record => record.DeviceId == deviceId);
                if (stored is not null) break;
                await Task.Delay(100);
            }
            Assert.NotNull(stored);
            Assert.Equal(expectedLiters, stored!.CurrentPeriodAllowedVolumeLiters);

            using var response = await http.GetAsync($"/api/v1/meters/{meterId}/telemetry?limit=10");
            Assert.Equal(HttpStatusCode.OK, response.StatusCode);
            using var json = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
            Assert.Equal(1, json.RootElement.GetProperty("total").GetInt32());
            var item = Assert.Single(json.RootElement.GetProperty("items").EnumerateArray());
            Assert.Equal(expectedLiters, item.GetProperty("currentPeriodAllowedVolumeLiters").GetDouble());
        }
        finally
        {
            tcp.Dispose();
            await using var cleanup = new WaterMeterDbContext(options);
            await cleanup.Devices.Where(device => device.Id == deviceId).ExecuteDeleteAsync();
        }
    }

    [Fact]
    public async Task DisconnectMidTelemetryFrameDoesNotSpoolOrAcknowledgeReport()
    {
        var connectionString = RequiredEnvironment("TEST_DATABASE_CONNECTION_STRING");
        var aesKey = RequiredEnvironment("TEST_WORKER_AES_KEY");
        ValidateTestDatabase(connectionString, aesKey);

        var meterId = Random.Shared.NextInt64(100_000_000_000, 999_999_999_999).ToString();
        var crypto = new AesCryptoService(aesKey);
        var parser = new FrameParser(crypto);
        var options = new DbContextOptionsBuilder<WaterMeterDbContext>()
            .UseNpgsql(connectionString, db => db.UseNodaTime())
            .Options;
        long deviceId;
        await using (var seed = new WaterMeterDbContext(options))
        {
            await seed.Database.MigrateAsync();
            var meter = new Device { SerialNumber = meterId, Status = (short)DeviceStatus.Active };
            seed.Devices.Add(meter);
            await seed.SaveChangesAsync();
            deviceId = meter.Id;
        }

        var spoolPath = Path.Combine(Path.GetTempPath(), $"mdm-partial-telemetry-{Guid.NewGuid():N}");
        var telemetrySpool = new DurableTelemetryBuffer(spoolPath);
        var port = GetFreePort();
        using var services = new ServiceCollection()
            .AddLogging()
            .AddDbContext<WaterMeterDbContext>(db => db.UseNpgsql(connectionString, npgsql => npgsql.UseNodaTime()))
            .AddScoped<IDeviceRegistry, DeviceRegistry>()
            .BuildServiceProvider();
        var sessions = new SessionManager();
        var logQueue = new LogQueue();
        var dispatcher = new FrameDispatcher(
            NullLogger<FrameDispatcher>.Instance,
            new ProtocolBuilder(crypto),
            sessions,
            telemetrySpool,
            services.GetRequiredService<IServiceScopeFactory>(),
            logQueue);
        var server = new TcpServer(
            port,
            parser,
            dispatcher,
            NullLogger<TcpServer>.Instance,
            logQueue,
            new SystemEventLogger(services),
            sessions,
            maxConnections: 2,
            idleTimeout: TimeSpan.FromSeconds(5),
            readBufferBytes: 4096,
            commandAttemptFinalizer: new CommandAttemptFinalizer(
                services.GetRequiredService<IServiceScopeFactory>()));
        using var shutdown = new CancellationTokenSource();
        var serverTask = server.StartAsync(shutdown.Token);
        using var tcp = new TcpClient();

        try
        {
            await tcp.ConnectAsync(IPAddress.Loopback, port);
            var stream = tcp.GetStream();
            await stream.WriteAsync(BuildHandshakeFrame(crypto, meterId));
            var handshakeResponse = ParseSingleFrame(parser, await ReadFrameAsync(stream));
            var sessionId = BinaryPrimitives.ReadUInt32BigEndian(handshakeResponse.DecryptedData.AsSpan(22, 4));
            Assert.NotEqual(0u, sessionId);
            await logQueue.Reader.ReadAsync().AsTask().WaitAsync(TimeSpan.FromSeconds(3));

            var report = BuildTelemetryReport(crypto, sessionId, mid: 1, frameNumber: 1);
            var completeFrame = ParseSingleFrame(new FrameParser(crypto), report);
            Assert.Equal(sessionId, completeFrame.SessionId);
            Assert.Equal((byte)1, completeFrame.DecryptedData[11]);
            Assert.Equal((ushort)0x70F2, BinaryPrimitives.ReadUInt16BigEndian(completeFrame.DecryptedData.AsSpan(12, 2)));
            await stream.WriteAsync(report.AsMemory(0, report.Length / 2));

            using (var noAcknowledgement = new CancellationTokenSource(TimeSpan.FromMilliseconds(300)))
            {
                await Assert.ThrowsAnyAsync<OperationCanceledException>(async () =>
                    await stream.ReadExactlyAsync(new byte[1], noAcknowledgement.Token));
            }

            tcp.Client.Shutdown(SocketShutdown.Send);
            Assert.True(await IsClosedAsync(stream, TimeSpan.FromSeconds(3)));

            await using (var verify = new WaterMeterDbContext(options))
                Assert.False(await verify.TelemetryRecords.AnyAsync(record => record.DeviceId == deviceId));
            Assert.Empty(Directory.GetFiles(spoolPath, "*.json"));
            Assert.Empty(Directory.GetFiles(spoolPath, "*.json.tmp"));
        }
        finally
        {
            tcp.Dispose();
            shutdown.Cancel();
            await serverTask.WaitAsync(TimeSpan.FromSeconds(5));
            telemetrySpool.Dispose();
            if (Directory.Exists(spoolPath)) Directory.Delete(spoolPath, recursive: true);
            await using var cleanup = new WaterMeterDbContext(options);
            await cleanup.Devices.Where(device => device.Id == deviceId).ExecuteDeleteAsync();
        }
    }

    [Fact]
    public async Task Authenticated_api_read_command_retries_on_same_silent_tcp_connection_and_completes()
    {
        var connectionString = RequiredEnvironment("TEST_DATABASE_CONNECTION_STRING");
        var httpBase = RequiredEnvironment("TEST_WORKER_HTTP_BASE_URL");
        var tcpHost = RequiredEnvironment("TEST_WORKER_TCP_HOST");
        var tcpPort = int.Parse(RequiredEnvironment("TEST_WORKER_TCP_PORT"));
        var aesKey = RequiredEnvironment("TEST_WORKER_AES_KEY");
        var username = RequiredEnvironment("TEST_WORKER_USERNAME");
        var password = RequiredEnvironment("TEST_WORKER_PASSWORD");
        var apiKey = RequiredEnvironment("TEST_WORKER_API_KEY");
        var adminApiKey = RequiredEnvironment("TEST_WORKER_ADMIN_API_KEY");
        var firmwareRoot = RequiredEnvironment("TEST_WORKER_FIRMWARE_ROOT");
        ValidateTestEnvironment(connectionString, httpBase, tcpHost, tcpPort, aesKey, username, password, apiKey,
            adminApiKey, firmwareRoot);

        var crypto = new AesCryptoService(aesKey);
        var parser = new FrameParser(crypto);
        var handshake = ParseSingleFrame(parser, Convert.FromHexString(HandshakeHex));
        var meterId = Utils.BcdToString(handshake.DecryptedData.AsSpan(3, 6))[..12];
        const string otherMeterId = "000000000099";
        var options = new DbContextOptionsBuilder<WaterMeterDbContext>()
            .UseNpgsql(connectionString, db => db.UseNodaTime())
            .Options;
        long otherRequestId;
        long otherFirmwareRequestId;
        long managedUserId = 0;
        long e2eOperatingUnitId = 0;

        await using (var db = new WaterMeterDbContext(options))
        {
            await db.Database.MigrateAsync();
            Assert.False(await db.Devices.AnyAsync(device =>
                    device.SerialNumber == meterId || device.SerialNumber == otherMeterId),
                "A fixed E2E fixture meter already exists in the isolated test database.");

            var tenant = await db.Tenants.SingleOrDefaultAsync(item => item.Code == "e2e-tenant");
            if (tenant is null)
            {
                tenant = new Tenant { Name = "E2E tenant", Code = "e2e-tenant", Status = TenantStatus.Active };
                db.Tenants.Add(tenant);
            }
            tenant.Status = TenantStatus.Active;
            var otherTenant = await db.Tenants.SingleOrDefaultAsync(item => item.Code == "e2e-other-tenant");
            if (otherTenant is null)
            {
                otherTenant = new Tenant
                {
                    Name = "Other E2E tenant", Code = "e2e-other-tenant", Status = TenantStatus.Active
                };
                db.Tenants.Add(otherTenant);
            }
            otherTenant.Status = TenantStatus.Active;
            await db.SaveChangesAsync();

            var operatingUnit = new OperatingUnit
            {
                TenantId = tenant.Id,
                Name = $"Command API E2E {Guid.NewGuid():N}"
            };
            db.OperatingUnits.Add(operatingUnit);
            await db.SaveChangesAsync();
            e2eOperatingUnitId = operatingUnit.Id;

            var meter = new Device
            {
                SerialNumber = meterId,
                Status = (short)DeviceStatus.Active,
                TenantId = tenant.Id,
                OperatingUnitId = operatingUnit.Id
            };
            var otherMeter = new Device
            {
                SerialNumber = otherMeterId,
                Status = (short)DeviceStatus.Active,
                TenantId = otherTenant.Id
            };
            db.Devices.AddRange(meter, otherMeter);
            await db.SaveChangesAsync();

            var foreignRequest = new DeviceCommandLog
            {
                DeviceId = otherMeter.Id,
                FunctionCode = 0x04,
                CommandId = 0x70DA,
                Status = DeviceCommandStatus.Pending,
                CreatedAt = SystemClock.Instance.GetCurrentInstant(),
                SentAt = Instant.MaxValue
            };
            db.DeviceCommandLogs.Add(foreignRequest);
            var foreignFirmwareRequest = new FirmwareUpgradeRequest
            {
                MeterId = otherMeterId,
                TargetVersion = "foreign-e2e-version",
                FilePath = Path.Combine(Path.GetTempPath(), "missing-foreign-e2e-firmware.bin"),
                FileSize = 4,
                FileCrc32 = 0x12345678,
                State = UpgradeState.Idle
            };
            db.FirmwareUpgradeRequests.Add(foreignFirmwareRequest);
            await db.SaveChangesAsync();
            otherRequestId = foreignRequest.Id;
            otherFirmwareRequestId = foreignFirmwareRequest.Id;
        }

        using var http = new HttpClient { BaseAddress = new Uri(httpBase) };
        try
        {
            using (var liveness = await http.GetAsync("/healthz"))
                Assert.Equal(HttpStatusCode.OK, liveness.StatusCode);
            using (var readiness = await http.GetAsync("/readyz"))
                Assert.Equal(HttpStatusCode.OK, readiness.StatusCode);
            using (var anonymousMetrics = await http.GetAsync("/metrics"))
                Assert.Equal(HttpStatusCode.Unauthorized, anonymousMetrics.StatusCode);
            using (var invalidMetricsRequest = new HttpRequestMessage(HttpMethod.Get, "/METRICS/"))
            {
                invalidMetricsRequest.Headers.Authorization =
                    new System.Net.Http.Headers.AuthenticationHeaderValue("Bearer", "wrong-token");
                using var invalidMetricsResponse = await http.SendAsync(invalidMetricsRequest);
                Assert.Equal(HttpStatusCode.Unauthorized, invalidMetricsResponse.StatusCode);
            }
            using (var metricsRequest = new HttpRequestMessage(HttpMethod.Get, "/metrics"))
            {
                metricsRequest.Headers.Authorization =
                    new System.Net.Http.Headers.AuthenticationHeaderValue(
                        "Bearer", "test-only-metrics-scrape-token-32-bytes");
                using var metricsResponse = await http.SendAsync(metricsRequest);
                Assert.Equal(HttpStatusCode.OK, metricsResponse.StatusCode);
                var metricsBody = await metricsResponse.Content.ReadAsStringAsync();
                Assert.Contains("telemetry_spool_records", metricsBody, StringComparison.OrdinalIgnoreCase);
                Assert.Contains("telemetry_spool_quarantined_records", metricsBody, StringComparison.OrdinalIgnoreCase);
                Assert.Contains("telemetry_reports_spool_quarantined_records", metricsBody, StringComparison.OrdinalIgnoreCase);
                Assert.Contains("telemetry_spool_quarantined_bytes", metricsBody, StringComparison.OrdinalIgnoreCase);
                Assert.Contains("telemetry_reports_spool_quarantined_bytes", metricsBody, StringComparison.OrdinalIgnoreCase);
                Assert.Contains("db_client_connection_count", metricsBody, StringComparison.OrdinalIgnoreCase);
                Assert.Contains("db_client_connection_max", metricsBody, StringComparison.OrdinalIgnoreCase);
                Assert.Contains("AriaSanjeshMDM", metricsBody, StringComparison.Ordinal);
                Assert.DoesNotContain("mdm_test_only_password", metricsBody, StringComparison.Ordinal);
            }

            var auditTestStartedAt = DateTime.UtcNow;
            using (var anonymousMeters = await http.GetAsync("/api/meters"))
                Assert.Equal(HttpStatusCode.Unauthorized, anonymousMeters.StatusCode);
            using (var anonymousVersionedMeters = await http.GetAsync("/api/v1/meters"))
                Assert.Equal(HttpStatusCode.Unauthorized, anonymousVersionedMeters.StatusCode);
            using (var anonymousTracking = await http.GetAsync("/api/requests/1"))
                Assert.Equal(HttpStatusCode.Unauthorized, anonymousTracking.StatusCode);
            using (var anonymousCommand = await http.PostAsJsonAsync($"/api/meters/{meterId}/commands", new
            {
                operation = "read", objectId = 0x70DA
            }))
                Assert.Equal(HttpStatusCode.Unauthorized, anonymousCommand.StatusCode);

            using (var reader = new HttpClient { BaseAddress = new Uri(httpBase) })
            {
                reader.DefaultRequestHeaders.Add("X-Api-Key", apiKey);
                using var readerMeters = await reader.GetAsync("/api/v1/meters");
                Assert.Equal(HttpStatusCode.OK, readerMeters.StatusCode);
                using var readerAudit = await reader.GetAsync("/api/v1/audit/events");
                Assert.Equal(HttpStatusCode.Forbidden, readerAudit.StatusCode);
                using var readerCommand = await reader.PostAsJsonAsync($"/api/meters/{meterId}/commands", new
                {
                    operation = "read", objectId = 0x70DA
                });
                Assert.Equal(HttpStatusCode.Forbidden, readerCommand.StatusCode);
                using var readerFirmware = await reader.PostAsync(
                    $"/api/meters/{meterId}/firmware", new ByteArrayContent(Array.Empty<byte>()));
                Assert.Equal(HttpStatusCode.Forbidden, readerFirmware.StatusCode);
            }
            await using (var deniedAuditDb = new WaterMeterDbContext(options))
            {
                var deniedAudits = await deniedAuditDb.SystemEventLogs.AsNoTracking()
                    .Where(entry => entry.Category == "ApiAudit" && entry.Message.Contains("role_read_only") &&
                        entry.Message.Contains(meterId) && entry.Timestamp >= auditTestStartedAt)
                    .Select(entry => entry.Message)
                    .ToListAsync();
                Assert.Equal(2, deniedAudits.Count);
                Assert.All(deniedAudits, message => Assert.DoesNotContain(apiKey, message));
                var auditReadDenial = await deniedAuditDb.SystemEventLogs.AsNoTracking()
                    .Where(entry => entry.Category == "ApiAudit" && entry.Timestamp >= auditTestStartedAt &&
                        entry.Message.Contains("audit.events.read") &&
                        entry.Message.Contains("system_administrator_required"))
                    .Select(entry => entry.Message)
                    .SingleAsync();
                Assert.DoesNotContain(apiKey, auditReadDenial);
            }

            using (var rejectedLogin = await http.PostAsJsonAsync(
                "/api/v1/auth/login", new { username, password = password + "-invalid" }))
                Assert.Equal(HttpStatusCode.Unauthorized, rejectedLogin.StatusCode);

            using var login = await http.PostAsJsonAsync("/api/v1/auth/login", new { username, password });
            Assert.Equal(HttpStatusCode.OK, login.StatusCode);
            using var loginJson = JsonDocument.Parse(await login.Content.ReadAsStringAsync());
            var token = loginJson.RootElement.GetProperty("accessToken").GetString();
            Assert.False(string.IsNullOrWhiteSpace(token));
            http.DefaultRequestHeaders.Authorization = new("Bearer", token);

            await using (var scopeDb = new WaterMeterDbContext(options))
            {
                var apiUser = await scopeDb.ApiUsers.SingleAsync(user =>
                    user.NormalizedUsername == username.Trim().ToUpperInvariant());
                scopeDb.ApiUserOperatingUnits.Add(new ApiUserOperatingUnit
                {
                    ApiUserId = apiUser.Id,
                    OperatingUnitId = e2eOperatingUnitId
                });
                await scopeDb.SaveChangesAsync();
            }

            await using (var loginAuditDb = new WaterMeterDbContext(options))
            {
                var loginAudits = await loginAuditDb.SystemEventLogs.AsNoTracking()
                    .Where(entry => entry.Category == "ApiAudit" && entry.Timestamp >= auditTestStartedAt &&
                        entry.Message.Contains("\"action\":\"auth.login\""))
                    .Select(entry => entry.Message)
                    .ToListAsync();
                Assert.Equal(2, loginAudits.Count);
                var deniedLoginAudit = Assert.Single(loginAudits, message =>
                    message.Contains("\"outcome\":\"denied\"", StringComparison.Ordinal));
                var successfulLoginAudit = Assert.Single(loginAudits, message =>
                    message.Contains("\"outcome\":\"succeeded\"", StringComparison.Ordinal));
                Assert.Contains("\"role\":\"TenantOperator\"", successfulLoginAudit, StringComparison.Ordinal);
                Assert.DoesNotContain(username, deniedLoginAudit, StringComparison.Ordinal);
                Assert.DoesNotContain(password, deniedLoginAudit, StringComparison.Ordinal);
                Assert.DoesNotContain(username, successfulLoginAudit, StringComparison.Ordinal);
                Assert.DoesNotContain(password, successfulLoginAudit, StringComparison.Ordinal);
                Assert.DoesNotContain(token!, successfulLoginAudit, StringComparison.Ordinal);
            }

            using (var adminAuditClient = new HttpClient { BaseAddress = new Uri(httpBase) })
            {
                adminAuditClient.DefaultRequestHeaders.Add("X-Api-Key", adminApiKey);
                using var auditResponse = await adminAuditClient.GetAsync("/api/v1/audit/events?limit=10");
                Assert.Equal(HttpStatusCode.OK, auditResponse.StatusCode);
                using var auditJson = JsonDocument.Parse(await auditResponse.Content.ReadAsStringAsync());
                Assert.InRange(auditJson.RootElement.GetArrayLength(), 1, 10);
                Assert.Contains(auditJson.RootElement.EnumerateArray(), entry =>
                    entry.GetProperty("message").GetString()!.Contains("auth.login", StringComparison.Ordinal));
                Assert.All(auditJson.RootElement.EnumerateArray(), entry =>
                    Assert.False(entry.TryGetProperty("exceptionDetails", out _)));
                using var invalidLimit = await adminAuditClient.GetAsync("/api/audit/events?limit=101");
                Assert.Equal(HttpStatusCode.BadRequest, invalidLimit.StatusCode);

                string managedUsername = "eu-" + Guid.NewGuid().ToString("N")[..12];
                const string managedMobilePhone = "09123334445";
                const string managedPassword = "Managed-Test-Password-1!";
                string managedInitialPassword;
                using var createManagedUser = await adminAuditClient.PostAsJsonAsync("/api/v1/users", new
                {
                    username = managedUsername,
                    role = "customer",
                    tenantCode = "e2e-tenant",
                    fullName = "کاربر مدیریت‌شده",
                    mobilePhone = managedMobilePhone
                });
                Assert.Equal(HttpStatusCode.Created, createManagedUser.StatusCode);
                using var createdUserJson = JsonDocument.Parse(await createManagedUser.Content.ReadAsStringAsync());
                managedUserId = createdUserJson.RootElement.GetProperty("id").GetInt64();
                managedInitialPassword = createdUserJson.RootElement.GetProperty("initialPassword").GetString()!;
                Assert.NotEqual(managedMobilePhone, managedInitialPassword);
                Assert.False(createdUserJson.RootElement.TryGetProperty("password", out _));
                Assert.False(createdUserJson.RootElement.TryGetProperty("passwordHash", out _));

                using var duplicateUser = await adminAuditClient.PostAsJsonAsync("/api/v1/users", new
                {
                    username = managedUsername.ToUpperInvariant(),
                    role = "customer",
                    tenantCode = "e2e-tenant",
                    fullName = "کاربر مدیریت‌شده",
                    mobilePhone = managedMobilePhone
                });
                Assert.Equal(HttpStatusCode.Conflict, duplicateUser.StatusCode);

                using var managedLogin = await adminAuditClient.PostAsJsonAsync("/api/v1/auth/login", new
                {
                    username = managedUsername,
                    password = managedInitialPassword
                });
                Assert.Equal(HttpStatusCode.OK, managedLogin.StatusCode);
                using var managedLoginJson = JsonDocument.Parse(await managedLogin.Content.ReadAsStringAsync());
                var managedToken = managedLoginJson.RootElement.GetProperty("accessToken").GetString();
                Assert.Equal("customer", managedLoginJson.RootElement.GetProperty("role").GetString());
                Assert.True(managedLoginJson.RootElement.GetProperty("mustChangePassword").GetBoolean());

                using var managedClient = new HttpClient { BaseAddress = new Uri(httpBase) };
                managedClient.DefaultRequestHeaders.Authorization = new("Bearer", managedToken);
                using (var initialPasswordChange = await managedClient.PostAsJsonAsync(
                    "/api/v1/auth/password", new { newPassword = managedPassword }))
                    Assert.Equal(HttpStatusCode.NoContent, initialPasswordChange.StatusCode);
                using (var currentUser = await managedClient.GetAsync("/api/v1/auth/me"))
                {
                    Assert.Equal(HttpStatusCode.OK, currentUser.StatusCode);
                    using var currentUserJson = JsonDocument.Parse(await currentUser.Content.ReadAsStringAsync());
                    Assert.Equal(managedUserId, currentUserJson.RootElement.GetProperty("id").GetInt64());
                    Assert.Equal(managedUsername, currentUserJson.RootElement.GetProperty("username").GetString());
                    Assert.Equal("customer", currentUserJson.RootElement.GetProperty("role").GetString());
                    Assert.Equal("e2e-tenant", currentUserJson.RootElement.GetProperty("tenant").GetProperty("code").GetString());
                    Assert.True(currentUserJson.RootElement.GetProperty("expiresAt").GetDateTime() > DateTime.UtcNow);
                }
                using (var managedMeters = await managedClient.GetAsync("/api/v1/meters"))
                    Assert.Equal(HttpStatusCode.OK, managedMeters.StatusCode);
                using (var readerCannotListUsers = await managedClient.GetAsync("/api/v1/users"))
                    Assert.Equal(HttpStatusCode.Forbidden, readerCannotListUsers.StatusCode);

                const string resetPassword = "Managed-Reset-Password-2!";
                using var resetManagedPassword = await adminAuditClient.PostAsJsonAsync(
                    $"/api/v1/users/{managedUserId}/password", new { password = resetPassword });
                Assert.Equal(HttpStatusCode.NoContent, resetManagedPassword.StatusCode);
                using (var revokedTokenResponse = await managedClient.GetAsync("/api/v1/meters"))
                    Assert.Equal(HttpStatusCode.Unauthorized, revokedTokenResponse.StatusCode);

                using var relogin = await adminAuditClient.PostAsJsonAsync("/api/v1/auth/login", new
                {
                    username = managedUsername,
                    password = resetPassword
                });
                Assert.Equal(HttpStatusCode.OK, relogin.StatusCode);
                using var reloginJson = JsonDocument.Parse(await relogin.Content.ReadAsStringAsync());
                managedClient.DefaultRequestHeaders.Authorization = new(
                    "Bearer", reloginJson.RootElement.GetProperty("accessToken").GetString());

                using var deactivateManagedUser = await adminAuditClient.PutAsJsonAsync(
                    $"/api/v1/users/{managedUserId}", new
                    {
                        role = "customer",
                        tenantCode = "e2e-tenant",
                        isActive = false
                    });
                Assert.Equal(HttpStatusCode.OK, deactivateManagedUser.StatusCode);
                using (var disabledAccountResponse = await managedClient.GetAsync("/api/v1/meters"))
                    Assert.Equal(HttpStatusCode.Unauthorized, disabledAccountResponse.StatusCode);
            }

            using (var missingIdempotencyKeyClient = new HttpClient { BaseAddress = new Uri(httpBase) })
            {
                missingIdempotencyKeyClient.DefaultRequestHeaders.Authorization = new("Bearer", token);
                using var missingKeyResponse = await missingIdempotencyKeyClient.PostAsJsonAsync(
                    $"/api/v1/meters/{meterId}/requests", new
                    {
                        functionCode = 0x04,
                        commands = new[] { new { commandId = 0x70DA, payloadBase64 = (string?)null } }
                    });
                Assert.Equal(HttpStatusCode.BadRequest, missingKeyResponse.StatusCode);
            }
            await using (var rejectedAuditDb = new WaterMeterDbContext(options))
            {
                var rejectedAudits = await rejectedAuditDb.SystemEventLogs.AsNoTracking()
                    .Where(entry => entry.Category == "ApiAudit" && entry.Timestamp >= auditTestStartedAt &&
                        entry.Message.Contains("\"outcome\":\"rejected\"") &&
                        entry.Message.Contains("\"statusCode\":400") &&
                        entry.Message.Contains("/api/v1/meters/{serialNumber}/requests"))
                    .Select(entry => entry.Message)
                    .ToListAsync();
                Assert.Single(rejectedAudits);
                Assert.DoesNotContain("Idempotency-Key", rejectedAudits[0]);
                Assert.DoesNotContain("payloadBase64", rejectedAudits[0]);
            }

            http.DefaultRequestHeaders.Add("Idempotency-Key", $"e2e-{Guid.NewGuid():N}");

            using (var versionedMeters = await http.GetAsync("/api/v1/meters"))
                Assert.Equal(HttpStatusCode.OK, versionedMeters.StatusCode);

            using (var metersResponse = await http.GetAsync("/api/meters"))
            {
                Assert.Equal(HttpStatusCode.OK, metersResponse.StatusCode);
                using var metersJson = JsonDocument.Parse(await metersResponse.Content.ReadAsStringAsync());
                var serials = metersJson.RootElement.GetProperty("items").EnumerateArray()
                    .Select(item => item.GetProperty("serialNumber").GetString())
                    .ToArray();
                Assert.Contains(meterId, serials);
                Assert.DoesNotContain(otherMeterId, serials);
            }

            using (var foreignMeterRequests = await http.GetAsync($"/api/meters/{otherMeterId}/requests"))
                Assert.Equal(HttpStatusCode.NotFound, foreignMeterRequests.StatusCode);
            using (var foreignMeterSettings = await http.GetAsync($"/api/meters/{otherMeterId}/settings"))
                Assert.Equal(HttpStatusCode.NotFound, foreignMeterSettings.StatusCode);
            using (var foreignRequest = await http.GetAsync($"/api/requests/{otherRequestId}"))
                Assert.Equal(HttpStatusCode.NotFound, foreignRequest.StatusCode);
            using (var foreignFirmwareStatus = await http.GetAsync($"/api/firmware/{otherFirmwareRequestId}"))
                Assert.Equal(HttpStatusCode.NotFound, foreignFirmwareStatus.StatusCode);

            using (var foreignFirmwareForm = new MultipartFormDataContent())
            {
                foreignFirmwareForm.Add(new ByteArrayContent([0x10, 0x20, 0x30, 0x40]), "file", "firmware.bin");
                foreignFirmwareForm.Add(new StringContent("2.0.0"), "targetVersion");
                foreignFirmwareForm.Add(new StringContent("1.0.0"), "currentVersion");
                using var foreignFirmwareSubmission = await http.PostAsync(
                    $"/api/meters/{otherMeterId}/firmware", foreignFirmwareForm);
                Assert.Equal(HttpStatusCode.Forbidden, foreignFirmwareSubmission.StatusCode);
            }

            using (var foreignRawCommand = await http.PostAsJsonAsync($"/api/meters/{otherMeterId}/requests", new
            {
                functionCode = 0x04,
                commands = new[] { new { commandId = 0x70DA, payloadBase64 = (string?)null } }
            }))
                Assert.Equal(HttpStatusCode.NotFound, foreignRawCommand.StatusCode);
            using (var foreignSmartCommand = await http.PostAsJsonAsync($"/api/meters/{otherMeterId}/commands", new
            {
                operation = "read", objectId = 0x70DA
            }))
                Assert.Equal(HttpStatusCode.NotFound, foreignSmartCommand.StatusCode);

            using var submission = await http.PostAsJsonAsync($"/api/meters/{meterId}/requests", new
            {
                functionCode = 0x04,
                commands = new[] { new { commandId = 0x70DA, payloadBase64 = (string?)null } }
            });
            var submissionBody = await submission.Content.ReadAsStringAsync();
            Assert.True(submission.StatusCode == HttpStatusCode.Accepted,
                $"Expected 202 Accepted, got {(int)submission.StatusCode}: {submissionBody}");
            using var submissionJson = JsonDocument.Parse(submissionBody);
            var requestId = submissionJson.RootElement.GetProperty("requestId").GetInt64();
            await using (var auditDb = new WaterMeterDbContext(options))
            {
                var audit = await auditDb.SystemEventLogs.AsNoTracking()
                    .SingleAsync(entry => entry.Category == "ApiAudit" && entry.Message.Contains("command.batch_submit") &&
                        entry.Message.Contains(meterId) && entry.Message.Contains(requestId.ToString()));
                Assert.Contains(meterId, audit.Message);
                Assert.Contains(requestId.ToString(), audit.Message);
                Assert.DoesNotContain(http.DefaultRequestHeaders.GetValues("Idempotency-Key").Single(), audit.Message);
            }

            using (var idempotencyConflict = await http.PostAsJsonAsync($"/api/v1/meters/{meterId}/requests", new
            {
                functionCode = 0x04,
                commands = new[] { new { commandId = 0x0002, payloadBase64 = (string?)null } }
            }))
                Assert.Equal(HttpStatusCode.Conflict, idempotencyConflict.StatusCode);

            var firstReadCommandSeen = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            var simulatorOptions = SimulatorOptions.Create(
                tcpHost, tcpPort, meterId, aesKey, 256, 120,
                SimulationScenario.ReadCommandRetry, 0x70DA, [0x01]);
            var simulatorTask = new FotaTerminalSimulator(simulatorOptions, message =>
            {
                if (message.StartsWith("Read command received.", StringComparison.Ordinal))
                    firstReadCommandSeen.TrySetResult();
            }).RunAsync();

            await firstReadCommandSeen.Task.WaitAsync(TimeSpan.FromSeconds(10));
            using var trackingJson = JsonDocument.Parse(await WaitForSentAttemptAsync(http, requestId));
            Assert.Equal("Pending", trackingJson.RootElement.GetProperty("status").GetString());
            Assert.Equal(1, trackingJson.RootElement.GetProperty("attemptCount").GetInt32());
            var attempts = trackingJson.RootElement.GetProperty("attempts");
            Assert.Equal(1, attempts.GetArrayLength());
            Assert.Equal("Sent", attempts[0].GetProperty("outcome").GetString());
            Assert.False(trackingJson.RootElement.GetProperty("nextActionAt").ValueKind == JsonValueKind.Null);

            await simulatorTask.WaitAsync(TimeSpan.FromSeconds(100));

            using var completedTracking = JsonDocument.Parse(
                await WaitForCommandStatusAsync(http, requestId, "Succeeded"));
            Assert.Equal("Succeeded", completedTracking.RootElement.GetProperty("status").GetString());
            Assert.Equal(2, completedTracking.RootElement.GetProperty("attemptCount").GetInt32());
            var completedAttempts = completedTracking.RootElement.GetProperty("attempts");
            Assert.Equal(2, completedAttempts.GetArrayLength());
            Assert.Equal(completedAttempts[0].GetProperty("sessionId").GetUInt32(),
                completedAttempts[1].GetProperty("sessionId").GetUInt32());
            Assert.Equal(completedAttempts[0].GetProperty("sequenceNumber").GetUInt16(),
                completedAttempts[1].GetProperty("sequenceNumber").GetUInt16());
            Assert.Equal("Sent", completedAttempts[1].GetProperty("outcome").GetString());

            using (var settingsResponse = await http.GetAsync($"/api/v1/meters/{meterId}/settings"))
            {
                Assert.Equal(HttpStatusCode.OK, settingsResponse.StatusCode);
                var settingsBody = await settingsResponse.Content.ReadAsStringAsync();
                Assert.DoesNotContain("responsePayload", settingsBody);
                using var settingsJson = JsonDocument.Parse(settingsBody);
                var valveSetting = settingsJson.RootElement.EnumerateArray()
                    .Single(item => item.GetProperty("objectId").GetString() == "0x70DA");
                Assert.Equal("enum", valveSetting.GetProperty("valueType").GetString());
                Assert.Equal(1, valveSetting.GetProperty("value").GetProperty("code").GetInt32());
                Assert.Equal("Lock Open (Valve Closed)",
                    valveSetting.GetProperty("value").GetProperty("label").GetString());
            }
            await using (var settingsDb = new WaterMeterDbContext(options))
            {
                var cachedValve = await settingsDb.DeviceSettingSnapshots.AsNoTracking()
                    .Include(snapshot => snapshot.Device)
                    .SingleAsync(snapshot => snapshot.Device.SerialNumber == meterId &&
                        snapshot.CommandId == 0x70DA);
                Assert.Equal(new byte[] { 0x01 }, cachedValve.RawValue);
                Assert.Contains("Lock Open", cachedValve.ValueJson, StringComparison.Ordinal);
            }

            http.DefaultRequestHeaders.Remove("Idempotency-Key");
            http.DefaultRequestHeaders.Add("Idempotency-Key", $"late-response-{Guid.NewGuid():N}");
            using var lateResponseSubmission = await http.PostAsJsonAsync($"/api/meters/{meterId}/requests", new
            {
                functionCode = 0x04,
                commands = new[] { new { commandId = 0x70DA, payloadBase64 = (string?)null } }
            });
            Assert.Equal(HttpStatusCode.Accepted, lateResponseSubmission.StatusCode);
            using var lateResponseSubmissionJson = JsonDocument.Parse(
                await lateResponseSubmission.Content.ReadAsStringAsync());
            var lateResponseRequestId = lateResponseSubmissionJson.RootElement.GetProperty("requestId").GetInt64();
            var allAttemptsSent = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            var lateResponseSimulatorOptions = SimulatorOptions.Create(
                tcpHost, tcpPort, meterId, aesKey, 256, 180,
                SimulationScenario.ReadCommandRetryLateResponse, 0x70DA, [0x01]);
            var lateResponseSimulatorTask = new FotaTerminalSimulator(lateResponseSimulatorOptions, message =>
            {
                if (message.StartsWith("Four read attempts sent", StringComparison.Ordinal))
                    allAttemptsSent.TrySetResult();
            }).RunAsync();

            await allAttemptsSent.Task.WaitAsync(TimeSpan.FromSeconds(110));
            using var timedOutTracking = JsonDocument.Parse(await WaitForCommandStatusAsync(
                http, lateResponseRequestId, "Timeout", TimeSpan.FromSeconds(40)));
            Assert.Equal(CommandRetryPolicy.MaximumAttempts,
                timedOutTracking.RootElement.GetProperty("attemptCount").GetInt32());
            Assert.False(lateResponseSimulatorTask.IsCompleted,
                "The simulator should keep its TCP connection open until it sends the delayed response.");

            await lateResponseSimulatorTask.WaitAsync(TimeSpan.FromSeconds(15));
            var finalAttempts = timedOutTracking.RootElement.GetProperty("attempts");
            Assert.Equal(4, finalAttempts.GetArrayLength());
            var lateSession = finalAttempts[0].GetProperty("sessionId").GetUInt32();
            var lateSequence = finalAttempts[0].GetProperty("sequenceNumber").GetUInt16();
            await using var lateAttemptDb = new WaterMeterDbContext(options);
            var lateAttemptTimes = await lateAttemptDb.DeviceCommandAttempts.AsNoTracking()
                .Where(attempt => attempt.DeviceCommandLogId == lateResponseRequestId)
                .OrderBy(attempt => attempt.AttemptNumber)
                .Select(attempt => attempt.SentAt)
                .ToListAsync();
            Assert.Equal(4, lateAttemptTimes.Count);
            for (var attemptIndex = 0; attemptIndex < 4; attemptIndex++)
            {
                Assert.Equal(lateSession, finalAttempts[attemptIndex].GetProperty("sessionId").GetUInt32());
                Assert.Equal(lateSequence, finalAttempts[attemptIndex].GetProperty("sequenceNumber").GetUInt16());
                Assert.Equal("Sent", finalAttempts[attemptIndex].GetProperty("outcome").GetString());
                if (attemptIndex > 0)
                {
                    Assert.True(lateAttemptTimes[attemptIndex - 1].HasValue);
                    Assert.True(lateAttemptTimes[attemptIndex].HasValue);
                    var spacing = lateAttemptTimes[attemptIndex]!.Value - lateAttemptTimes[attemptIndex - 1]!.Value;
                    Assert.InRange(spacing.TotalSeconds, 30, 40);
                }
            }
            // Let the worker dispatch the simulator's late frame before checking that
            // a terminal command cannot be reopened by a response arriving afterward.
            await Task.Delay(500);
            using var lateResponseTracking = JsonDocument.Parse(
                await http.GetStringAsync($"/api/requests/{lateResponseRequestId}"));
            Assert.Equal("Timeout", lateResponseTracking.RootElement.GetProperty("status").GetString());
            Assert.Equal(CommandRetryPolicy.MaximumAttempts,
                lateResponseTracking.RootElement.GetProperty("attemptCount").GetInt32());
            Assert.Equal(JsonValueKind.Null,
                lateResponseTracking.RootElement.GetProperty("responsePayload").ValueKind);

            http.DefaultRequestHeaders.Remove("Idempotency-Key");
            http.DefaultRequestHeaders.Add("Idempotency-Key", $"negative-read-{Guid.NewGuid():N}");
            using var rejectedReadSubmission = await http.PostAsJsonAsync($"/api/meters/{meterId}/requests", new
            {
                functionCode = 0x04,
                commands = new[] { new { commandId = 0x70DA, payloadBase64 = (string?)null } }
            });
            Assert.Equal(HttpStatusCode.Accepted, rejectedReadSubmission.StatusCode);
            using var rejectedReadSubmissionJson = JsonDocument.Parse(
                await rejectedReadSubmission.Content.ReadAsStringAsync());
            var rejectedReadRequestId = rejectedReadSubmissionJson.RootElement.GetProperty("requestId").GetInt64();
            var rejectedReadSimulator = SimulatorOptions.Create(
                tcpHost, tcpPort, meterId, aesKey, 256, 10,
                SimulationScenario.ReadCommand, 0x70DA, commandResponseRejected: true);
            await new FotaTerminalSimulator(rejectedReadSimulator, _ => { }).RunAsync();
            using var rejectedReadTracking = JsonDocument.Parse(
                await WaitForCommandStatusAsync(http, rejectedReadRequestId, "Failed"));
            Assert.Equal("Failed", rejectedReadTracking.RootElement.GetProperty("status").GetString());
            await using (var rejectedReadDb = new WaterMeterDbContext(options))
            {
                var rejectedCommand = await rejectedReadDb.DeviceCommandLogs
                    .SingleAsync(item => item.Id == rejectedReadRequestId);
                Assert.Equal(DeviceCommandStatus.Failed, rejectedCommand.Status);
                Assert.Contains("Terminal does not recognize", rejectedCommand.ExecutionResult);
                Assert.Equal(1, rejectedCommand.AttemptCount);
            }

            using var firmwareForm = new MultipartFormDataContent();
            var firmwareBytes = Enumerable.Range(0, 600).Select(i => (byte)(i % 256)).ToArray();
            firmwareForm.Add(new ByteArrayContent(firmwareBytes), "file", "../../unsafe.bin");
            firmwareForm.Add(new StringContent("1.2.0"), "targetVersion");
            firmwareForm.Add(new StringContent("1.0.0"), "currentVersion");
            using var firmwareAdmin = new HttpClient { BaseAddress = new Uri(httpBase) };
            firmwareAdmin.DefaultRequestHeaders.Add("X-Api-Key", adminApiKey);
            using var firmwareSubmission = await firmwareAdmin.PostAsync($"/api/meters/{meterId}/firmware", firmwareForm);
            Assert.Equal(HttpStatusCode.Accepted, firmwareSubmission.StatusCode);
            using var firmwareSubmissionJson = JsonDocument.Parse(await firmwareSubmission.Content.ReadAsStringAsync());
            var firmwareRequestId = firmwareSubmissionJson.RootElement.GetProperty("requestId").GetInt64();
            using var firmwareStatus = await http.GetAsync($"/api/firmware/{firmwareRequestId}");
            Assert.Equal(HttpStatusCode.OK, firmwareStatus.StatusCode);

            await using (var firmwareDb = new WaterMeterDbContext(options))
            {
                var audit = await firmwareDb.SystemEventLogs.AsNoTracking().SingleAsync(entry =>
                    entry.Category == "ApiAudit" && entry.Message.Contains("firmware.submit") &&
                    entry.Timestamp >= auditTestStartedAt && entry.Message.Contains(meterId) &&
                    entry.Message.Contains($"\"requestId\":{firmwareRequestId}"));
                Assert.DoesNotContain("unsafe.bin", audit.Message);
                var firmwareRequest = await firmwareDb.FirmwareUpgradeRequests.AsNoTracking()
                    .SingleAsync(item => item.Id == firmwareRequestId);
                var root = Path.GetFullPath(firmwareRoot) + Path.DirectorySeparatorChar;
                var storedPath = Path.GetFullPath(firmwareRequest.FilePath);
                Assert.StartsWith(root, storedPath, StringComparison.Ordinal);
                Assert.Equal(Path.GetFileName(storedPath), storedPath[(root.Length)..]);
                Assert.True(File.Exists(storedPath));
                Assert.Equal(firmwareBytes, await File.ReadAllBytesAsync(storedPath));
            }

            // A communication gap beyond the resume threshold must not expire a
            // firmware operation whose final 24-hour deadline has not elapsed.
            await using (var pausedFirmwareDb = new WaterMeterDbContext(options))
            {
                var pausedRequest = await pausedFirmwareDb.FirmwareUpgradeRequests
                    .SingleAsync(item => item.Id == firmwareRequestId);
                pausedRequest.State = UpgradeState.DataTransferring;
                pausedRequest.CurrentOffset = 256;
                pausedRequest.CreatedAt = DateTime.UtcNow.AddHours(-1);
                pausedRequest.LastUpdatedAt = DateTime.UtcNow.AddMinutes(-11);
                await pausedFirmwareDb.SaveChangesAsync();
            }

            var firmwareMessages = new List<string>();
            var firmwareSimulator = SimulatorOptions.Create(
                tcpHost, tcpPort, meterId, aesKey, 256, 30, SimulationScenario.ReconnectResume);
            using var allowFirmwareSimulatorToContinue = new ManualResetEventSlim(false);
            using var allowTerminalToAcknowledgeDownload = new ManualResetEventSlim(false);
            var secondChunkReceived = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            var nextChunkReceived = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            var directChunkCount = 0;
            var firmwareSimulatorTask = Task.Run(() => new FotaTerminalSimulator(firmwareSimulator, message =>
            {
                firmwareMessages.Add(message);
                if (message.Contains("4307 received directly after reconnect. Offset=256, Length=256", StringComparison.Ordinal) &&
                    Interlocked.Increment(ref directChunkCount) == 2)
                {
                    secondChunkReceived.TrySetResult();
                    if (!allowFirmwareSimulatorToContinue.Wait(TimeSpan.FromSeconds(15)))
                        throw new TimeoutException("Test did not release the simulated terminal after the unacknowledged chunk.");
                }
                if (message.Contains("4307 received. Offset=512, Length=88", StringComparison.Ordinal))
                {
                    nextChunkReceived.TrySetResult();
                    if (!allowTerminalToAcknowledgeDownload.Wait(TimeSpan.FromSeconds(15)))
                        throw new TimeoutException("Test did not release the simulated terminal to report download completion.");
                }
            }).RunAsync());

            await secondChunkReceived.Task.WaitAsync(TimeSpan.FromSeconds(15));
            await using (var beforeAckDb = new WaterMeterDbContext(options))
            {
                var beforeAck = await beforeAckDb.FirmwareUpgradeRequests.AsNoTracking()
                    .SingleAsync(item => item.Id == firmwareRequestId);
                Assert.Equal(256, beforeAck.CurrentOffset);
            }

            allowFirmwareSimulatorToContinue.Set();
            await nextChunkReceived.Task.WaitAsync(TimeSpan.FromSeconds(15));
            await using (var afterSegmentAckDb = new WaterMeterDbContext(options))
            {
                var afterSegmentAck = await afterSegmentAckDb.FirmwareUpgradeRequests.AsNoTracking()
                    .SingleAsync(item => item.Id == firmwareRequestId);
                Assert.Equal(512, afterSegmentAck.CurrentOffset);
            }

            allowTerminalToAcknowledgeDownload.Set();
            await firmwareSimulatorTask;
            Assert.Contains("Simulating TCP disconnect after receiving offset 256 without ACK.", firmwareMessages);
            Assert.Contains("Reconnecting; server should resend unacknowledged offset 256.", firmwareMessages);
            Assert.Equal(2, firmwareMessages.Count(message => message.Contains(
                "4307 received directly after reconnect. Offset=256, Length=256", StringComparison.Ordinal)));
            Assert.Contains("4307 received. Offset=512, Length=88", firmwareMessages);
            Assert.Contains(firmwareMessages, message => message.Contains(
                "Download ACK (4304 status 0x03) accepted after reconnect", StringComparison.Ordinal));
            Assert.Equal(3, firmwareMessages.Count(message => message.StartsWith("Handshake accepted.", StringComparison.Ordinal)));

            using (var completedFirmwareResponse = await http.GetAsync($"/api/firmware/{firmwareRequestId}"))
            {
                Assert.Equal(HttpStatusCode.OK, completedFirmwareResponse.StatusCode);
                using var completedFirmware = JsonDocument.Parse(await completedFirmwareResponse.Content.ReadAsStringAsync());
                Assert.Equal("Completed", completedFirmware.RootElement.GetProperty("state").GetString());
                Assert.Equal(firmwareBytes.Length, completedFirmware.RootElement.GetProperty("currentOffset").GetInt32());
                Assert.Equal(JsonValueKind.Null, completedFirmware.RootElement.GetProperty("lastErrorMessage").ValueKind);
            }
            await using (var completedDb = new WaterMeterDbContext(options))
            {
                var device = await completedDb.Devices.AsNoTracking().SingleAsync(item => item.SerialNumber == meterId);
                Assert.Equal("1.2.0", device.FirmwareVersion);
                var resumedChunks = await completedDb.FirmwareChunkLogs.AsNoTracking()
                    .Where(item => item.FirmwareUpgradeRequestId == firmwareRequestId)
                    .OrderBy(item => item.Id)
                    .Select(item => new { item.SessionId, item.Offset, item.Length })
                    .ToListAsync();
                Assert.Equal(new[] { 256, 256, 512 }, resumedChunks.Select(item => item.Offset));
                Assert.Equal(new[] { 256, 256, 88 }, resumedChunks.Select(item => item.Length));
                Assert.NotEqual(resumedChunks[0].SessionId, resumedChunks[1].SessionId);
            }

            long expiredFirmwareRequestId;
            await using (var expiredSeed = new WaterMeterDbContext(options))
            {
                var priorRequest = await expiredSeed.FirmwareUpgradeRequests
                    .AsNoTracking().SingleAsync(item => item.Id == firmwareRequestId);
                var expiredRequest = new FirmwareUpgradeRequest
                {
                    MeterId = meterId,
                    TargetVersion = "1.3.0",
                    FilePath = priorRequest.FilePath,
                    FileSize = priorRequest.FileSize,
                    FileCrc32 = priorRequest.FileCrc32,
                    State = UpgradeState.Idle,
                    CreatedAt = DateTime.UtcNow.AddHours(-25),
                    LastUpdatedAt = DateTime.UtcNow.AddHours(-25)
                };
                expiredSeed.FirmwareUpgradeRequests.Add(expiredRequest);
                await expiredSeed.SaveChangesAsync();
                expiredFirmwareRequestId = expiredRequest.Id;
            }

            var expiredFirmwareSimulator = SimulatorOptions.Create(
                tcpHost, tcpPort, meterId, aesKey, 256, 5, SimulationScenario.Success);
            await Assert.ThrowsAsync<InvalidOperationException>(() =>
                new FotaTerminalSimulator(expiredFirmwareSimulator, _ => { }).RunAsync());
            using (var expiredFirmwareResponse = await http.GetAsync($"/api/firmware/{expiredFirmwareRequestId}"))
            {
                Assert.Equal(HttpStatusCode.OK, expiredFirmwareResponse.StatusCode);
                using var expiredFirmware = JsonDocument.Parse(await expiredFirmwareResponse.Content.ReadAsStringAsync());
                Assert.Equal("Failed", expiredFirmware.RootElement.GetProperty("state").GetString());
                Assert.Contains("24-hour operation deadline",
                    expiredFirmware.RootElement.GetProperty("lastErrorMessage").GetString());
            }

            long staleFirmwareRequestId;
            await using (var staleSeed = new WaterMeterDbContext(options))
            {
                var priorRequest = await staleSeed.FirmwareUpgradeRequests
                    .AsNoTracking().SingleAsync(item => item.Id == firmwareRequestId);
                var staleRequest = new FirmwareUpgradeRequest
                {
                    MeterId = meterId,
                    TargetVersion = "1.4.0",
                    FilePath = priorRequest.FilePath,
                    FileSize = priorRequest.FileSize,
                    FileCrc32 = priorRequest.FileCrc32,
                    State = UpgradeState.DataTransferring,
                    CurrentOffset = 256,
                    CreatedAt = DateTime.UtcNow.AddHours(-26),
                    LastUpdatedAt = DateTime.UtcNow.AddHours(-26)
                };
                staleSeed.FirmwareUpgradeRequests.Add(staleRequest);
                await staleSeed.SaveChangesAsync();
                staleFirmwareRequestId = staleRequest.Id;
            }

            using (var replacementFirmwareForm = new MultipartFormDataContent())
            {
                replacementFirmwareForm.Add(
                    new ByteArrayContent(Enumerable.Range(0, 32).Select(index => (byte)index).ToArray()),
                    "file",
                    "replacement.bin");
                replacementFirmwareForm.Add(new StringContent("1.5.0"), "targetVersion");
                replacementFirmwareForm.Add(new StringContent("1.2.0"), "currentVersion");
                using var replacementFirmwareAdmin = new HttpClient { BaseAddress = new Uri(httpBase) };
                replacementFirmwareAdmin.DefaultRequestHeaders.Add("X-Api-Key", adminApiKey);
                using var replacementSubmission = await replacementFirmwareAdmin.PostAsync(
                    $"/api/meters/{meterId}/firmware", replacementFirmwareForm);
                Assert.Equal(HttpStatusCode.Accepted, replacementSubmission.StatusCode);
                using var staleStatus = await http.GetAsync($"/api/firmware/{staleFirmwareRequestId}");
                Assert.Equal(HttpStatusCode.OK, staleStatus.StatusCode);
                using var staleJson = JsonDocument.Parse(await staleStatus.Content.ReadAsStringAsync());
                Assert.Equal("Failed", staleJson.RootElement.GetProperty("state").GetString());
            }

            using (var smartCommandClient = new HttpClient { BaseAddress = new Uri(httpBase) })
            {
                smartCommandClient.DefaultRequestHeaders.Authorization = new("Bearer", token);
                smartCommandClient.DefaultRequestHeaders.Add("Idempotency-Key", $"smart-{Guid.NewGuid():N}");
                using var smartSubmission = await smartCommandClient.PostAsJsonAsync(
                    $"/api/v2/meters/{meterId}/commands", new { operation = "read", objectId = 0x70DA });
                Assert.Equal(HttpStatusCode.Accepted, smartSubmission.StatusCode);
                using var smartJson = JsonDocument.Parse(await smartSubmission.Content.ReadAsStringAsync());
                var smartRequestId = smartJson.RootElement.GetProperty("requestId").GetInt64();
                Assert.Equal($"/api/v2/requests/{smartRequestId}", smartSubmission.Headers.Location?.OriginalString);
                Assert.Equal("Pending", smartJson.RootElement.GetProperty("status").GetString());
                using (var replayedSubmission = await smartCommandClient.PostAsJsonAsync(
                           $"/api/v2/meters/{meterId}/commands", new { operation = "read", objectId = 0x70DA }))
                {
                    Assert.Equal(HttpStatusCode.Accepted, replayedSubmission.StatusCode);
                    using var replayedJson = JsonDocument.Parse(await replayedSubmission.Content.ReadAsStringAsync());
                    Assert.Equal(smartRequestId, replayedJson.RootElement.GetProperty("requestId").GetInt64());
                    Assert.True(replayedJson.RootElement.GetProperty("replayed").GetBoolean());
                }
                using (var conflictingSubmission = await smartCommandClient.PostAsJsonAsync(
                           $"/api/v2/meters/{meterId}/commands", new { operation = "read", objectId = 0x0002 }))
                {
                    Assert.Equal(HttpStatusCode.Conflict, conflictingSubmission.StatusCode);
                    Assert.Equal("application/problem+json", conflictingSubmission.Content.Headers.ContentType?.MediaType);
                }
                using (var trackedRequest = await smartCommandClient.GetAsync($"/api/v2/requests/{smartRequestId}"))
                    Assert.Equal(HttpStatusCode.OK, trackedRequest.StatusCode);
                await using var auditDb = new WaterMeterDbContext(options);
                var audits = await auditDb.SystemEventLogs.AsNoTracking()
                    .Where(entry =>
                    entry.Category == "ApiAudit" && entry.Message.Contains("command.submit") &&
                    entry.Message.Contains(meterId) &&
                    entry.Message.Contains($"\"requestId\":{smartRequestId},"))
                    .Select(entry => entry.Message)
                    .ToListAsync();
                Assert.True(audits.Count >= 2, "Both the initial request and its idempotent replay must be audited.");
                Assert.All(audits, audit => Assert.DoesNotContain("smart-", audit));
            }

        }
        finally
        {
            await using var db = new WaterMeterDbContext(options);
            var firmwarePaths = await db.FirmwareUpgradeRequests
                .Where(request => request.MeterId == meterId || request.MeterId == otherMeterId)
                .Select(request => request.FilePath)
                .ToListAsync();
            foreach (var path in firmwarePaths)
                if (File.Exists(path)) File.Delete(path);
            await db.FirmwareUpgradeRequests
                .Where(request => request.MeterId == meterId || request.MeterId == otherMeterId)
                .ExecuteDeleteAsync();
            if (managedUserId != 0)
                await db.ApiUsers.Where(user => user.Id == managedUserId).ExecuteDeleteAsync();
            if (e2eOperatingUnitId != 0)
                await db.ApiUserOperatingUnits
                    .Where(assignment => assignment.OperatingUnitId == e2eOperatingUnitId)
                    .ExecuteDeleteAsync();
            await db.Devices.Where(device => device.SerialNumber == meterId || device.SerialNumber == otherMeterId)
                .ExecuteDeleteAsync();
            if (e2eOperatingUnitId != 0)
                await db.OperatingUnits.Where(unit => unit.Id == e2eOperatingUnitId).ExecuteDeleteAsync();
        }
    }

    [Theory]
    [InlineData(FrameFaultMode.BadCrc)]
    [InlineData(FrameFaultMode.BadLength)]
    [InlineData(FrameFaultMode.BadTail)]
    [InlineData(FrameFaultMode.InvalidPadding)]
    public async Task Malformed_terminal_report_is_ignored_after_tcp_write_failure(FrameFaultMode faultMode)
    {
        var connectionString = RequiredEnvironment("TEST_DATABASE_CONNECTION_STRING");
        var aesKey = RequiredEnvironment("TEST_WORKER_AES_KEY");
        ValidateTestDatabase(connectionString, aesKey);

        var crypto = new AesCryptoService(aesKey);
        var parser = new FrameParser(crypto);
        var handshake = ParseSingleFrame(parser, Convert.FromHexString(HandshakeHex));
        var meterId = Utils.BcdToString(handshake.DecryptedData.AsSpan(3, 6))[..12];
        var options = new DbContextOptionsBuilder<WaterMeterDbContext>()
            .UseNpgsql(connectionString, db => db.UseNodaTime())
            .Options;
        var tenantCode = $"e2e-write-failure-{Guid.NewGuid():N}";
        long requestId = 0;
        var tenantId = 0L;

        await using (var db = new WaterMeterDbContext(options))
        {
            await db.Database.MigrateAsync();
            Assert.False(await db.Devices.AnyAsync(device => device.SerialNumber == meterId),
                "A fixed partial-write E2E fixture meter already exists in the isolated test database.");
            var tenant = new Tenant
            {
                Name = "E2E write failure tenant",
                Code = tenantCode,
                Status = TenantStatus.Active
            };
            db.Tenants.Add(tenant);
            await db.SaveChangesAsync();
            tenantId = tenant.Id;

            var meter = new Device
            {
                SerialNumber = meterId,
                Status = (short)DeviceStatus.Active,
                TenantId = tenantId,
                HasPendingCommands = true
            };
            db.Devices.Add(meter);
            await db.SaveChangesAsync();

            var command = new DeviceCommandLog
            {
                DeviceId = meter.Id,
                FunctionCode = ProtocolConstants.FunCodeReadData,
                CommandId = 0x70DA,
                Status = DeviceCommandStatus.Pending,
                CreatedAt = SystemClock.Instance.GetCurrentInstant(),
                SentAt = Instant.MaxValue,
                RequestPayload = Array.Empty<byte>()
            };
            db.DeviceCommandLogs.Add(command);
            await db.SaveChangesAsync();
            requestId = command.Id;
        }

        var port = GetFreePort();
        using var serviceProvider = new ServiceCollection()
            .AddLogging()
            .AddDbContext<WaterMeterDbContext>(db => db.UseNpgsql(connectionString, npgsql => npgsql.UseNodaTime()))
            .AddScoped<IDeviceRegistry, DeviceRegistry>()
            .BuildServiceProvider();
        var sessions = new SessionManager();
        var dispatcher = new FrameDispatcher(
            NullLogger<FrameDispatcher>.Instance,
            new ProtocolBuilder(crypto),
            sessions,
            new TelemetryBuffer(),
            serviceProvider.GetRequiredService<IServiceScopeFactory>(),
            new LogQueue());
        var failOutboundWrite = 0;
        var server = new TcpServer(
            port,
            parser,
            dispatcher,
            NullLogger<TcpServer>.Instance,
            new LogQueue(),
            new SystemEventLogger(serviceProvider),
            sessions,
            maxConnections: 2,
            idleTimeout: TimeSpan.FromSeconds(5),
            readBufferBytes: 4096,
            commandAttemptFinalizer: new CommandAttemptFinalizer(
                serviceProvider.GetRequiredService<IServiceScopeFactory>()),
            outboundStreamFactory: stream => new PartialWriteFailureStream(
                stream,
                bytesBeforeFailure: 5,
                () => Volatile.Read(ref failOutboundWrite) == 1));
        using var shutdown = new CancellationTokenSource();
        var serverTask = server.StartAsync(shutdown.Token);
        using var tcp = new TcpClient();

        try
        {
            await tcp.ConnectAsync(IPAddress.Loopback, port);
            var stream = tcp.GetStream();
            await stream.WriteAsync(Convert.FromHexString(HandshakeHex));
            var handshakeResponse = ParseSingleFrame(parser, await ReadFrameAsync(stream));
            var sessionId = BinaryPrimitives.ReadUInt32BigEndian(handshakeResponse.DecryptedData.AsSpan(22, 4));
            Assert.NotEqual(0u, sessionId);
            Interlocked.Exchange(ref failOutboundWrite, 1);

            await stream.WriteAsync(BuildEmptyReport(crypto, sessionId, mid: 1, frameNumber: 1));
            var partialFrame = new byte[5];
            await stream.ReadExactlyAsync(partialFrame).AsTask().WaitAsync(TimeSpan.FromSeconds(3));
            Assert.Equal(ProtocolConstants.Head, partialFrame[0]);
            Assert.True(await IsClosedAsync(stream, TimeSpan.FromSeconds(3)));

            var attempt = await WaitForAttemptOutcomeAsync(options, requestId, "WriteFailedUnknown");
            Assert.Equal("WriteFailedUnknown", attempt.Outcome);
            Assert.Null(attempt.SentAt);
            await using var verify = new WaterMeterDbContext(options);
            Assert.Equal(DeviceCommandStatus.Pending,
                await verify.DeviceCommandLogs.Where(item => item.Id == requestId)
                    .Select(item => item.Status).SingleAsync());
            Assert.Equal(Instant.MaxValue,
                await verify.DeviceCommandLogs.Where(item => item.Id == requestId)
                    .Select(item => item.SentAt).SingleAsync());
            Assert.Equal(1, await verify.DeviceCommandLogs.Where(item => item.Id == requestId)
                .Select(item => item.AttemptCount).SingleAsync());

            Interlocked.Exchange(ref failOutboundWrite, 0);
            var malformedOutput = new List<string>();
            var malformedOptions = SimulatorOptions.Create(
                IPAddress.Loopback.ToString(),
                port,
                meterId,
                aesKey,
                chunkSize: 256,
                timeoutSeconds: 5,
                SimulationScenario.MalformedReport,
                faultMode: faultMode);
            using var malformedTimeout = new CancellationTokenSource(TimeSpan.FromSeconds(10));
            await new FotaTerminalSimulator(malformedOptions, malformedOutput.Add)
                .RunAsync(malformedTimeout.Token);
            Assert.Contains(malformedOutput, line =>
                line.Contains("No server response received", StringComparison.Ordinal));

            await using var afterMalformed = new WaterMeterDbContext(options);
            Assert.Equal(DeviceCommandStatus.Pending,
                await afterMalformed.DeviceCommandLogs.Where(item => item.Id == requestId)
                    .Select(item => item.Status).SingleAsync());
            Assert.Equal(1, await afterMalformed.DeviceCommandLogs.Where(item => item.Id == requestId)
                .Select(item => item.AttemptCount).SingleAsync());
        }
        finally
        {
            tcp.Dispose();
            shutdown.Cancel();
            await serverTask.WaitAsync(TimeSpan.FromSeconds(3));
            await using var cleanup = new WaterMeterDbContext(options);
            await cleanup.Devices.Where(device => device.SerialNumber == meterId).ExecuteDeleteAsync();
            await cleanup.Tenants.Where(tenant => tenant.Id == tenantId).ExecuteDeleteAsync();
        }
    }

    private static byte[] BuildEmptyReport(AesCryptoService crypto, uint sessionId, byte mid, ushort frameNumber)
    {
        var business = new byte[12];
        BinaryPrimitives.WriteUInt32BigEndian(business, sessionId);
        BinaryPrimitives.WriteUInt16BigEndian(business.AsSpan(4), frameNumber);
        BinaryPrimitives.WriteUInt16BigEndian(business.AsSpan(6), 1); // Function and empty object count.
        business[8] = 0x01; // Terminal report.
        BinaryPrimitives.WriteUInt16BigEndian(business.AsSpan(9), 1);
        business[11] = 0;
        var encrypted = crypto.Encrypt(business);
        var packet = new byte[10 + encrypted.Length];
        packet[0] = ProtocolConstants.Head;
        packet[1] = ProtocolConstants.TypeTransport;
        BinaryPrimitives.WriteUInt16BigEndian(packet.AsSpan(3), (ushort)packet.Length);
        packet[5] = mid;
        packet[6] = ProtocolConstants.ControlReporting;
        encrypted.CopyTo(packet.AsSpan(7));
        BinaryPrimitives.WriteUInt16BigEndian(packet.AsSpan(packet.Length - 3),
            Crc16.Calculate(packet.AsSpan(5, packet.Length - 8)));
        packet[^1] = ProtocolConstants.Tail;
        return packet;
    }

    private static byte[] BuildHandshakeFrame(AesCryptoService crypto, string meterId)
    {
        var business = new byte[41];
        BinaryPrimitives.WriteUInt16BigEndian(business, 0x0902);
        business[2] = (byte)meterId.Length;
        Utils.StringToBcd(meterId).CopyTo(business, 3);
        business[20] = 0x01;
        var now = DateTime.UtcNow;
        business[21] = Utils.ByteToBcd(now.Year % 100);
        business[22] = Utils.ByteToBcd(now.Month);
        business[23] = Utils.ByteToBcd(now.Day);
        business[24] = Utils.ByteToBcd(now.Hour);
        business[25] = Utils.ByteToBcd(now.Minute);
        business[26] = Utils.ByteToBcd(now.Second);
        BinaryPrimitives.WriteUInt16BigEndian(business.AsSpan(32, 2), 0x0002);
        business[34] = 0x01;
        business[35] = 0x05;

        var encrypted = crypto.Encrypt(business);
        var frame = new byte[10 + encrypted.Length];
        frame[0] = ProtocolConstants.Head;
        frame[1] = ProtocolConstants.TypeHandshake;
        BinaryPrimitives.WriteUInt16BigEndian(frame.AsSpan(3), (ushort)frame.Length);
        frame[5] = 1;
        frame[6] = 0x01;
        encrypted.CopyTo(frame, 7);
        BinaryPrimitives.WriteUInt16BigEndian(frame.AsSpan(frame.Length - 3),
            Crc16.Calculate(frame.AsSpan(5, frame.Length - 8)));
        frame[^1] = ProtocolConstants.Tail;
        return frame;
    }

    private static byte[] BuildTelemetryReport(
        AesCryptoService crypto,
        uint sessionId,
        byte mid,
        ushort frameNumber,
        long currentPeriodAllowedRaw = 0)
    {
        var business = new byte[65];
        BinaryPrimitives.WriteUInt32BigEndian(business, sessionId);
        BinaryPrimitives.WriteUInt16BigEndian(business.AsSpan(4), frameNumber);
        BinaryPrimitives.WriteUInt16BigEndian(business.AsSpan(6), (ushort)(business.Length - 11));
        business[8] = 0x01;
        BinaryPrimitives.WriteUInt16BigEndian(business.AsSpan(9), 1);
        business[11] = 1;
        BinaryPrimitives.WriteUInt16BigEndian(business.AsSpan(12), 0x70F2);
        business[14] = 50;
        new byte[] { 0x26, 0x10, 0x15, 0x12, 0x00, 0x00 }.CopyTo(business, 15);
        for (var index = 4; index >= 0; index--)
        {
            business[39 + index] = (byte)currentPeriodAllowedRaw;
            currentPeriodAllowedRaw >>= 8;
        }

        var encrypted = crypto.Encrypt(business);
        var packet = new byte[10 + encrypted.Length];
        packet[0] = ProtocolConstants.Head;
        packet[1] = ProtocolConstants.TypeTransport;
        BinaryPrimitives.WriteUInt16BigEndian(packet.AsSpan(3), (ushort)packet.Length);
        packet[5] = mid;
        packet[6] = ProtocolConstants.ControlReporting;
        encrypted.CopyTo(packet.AsSpan(7));
        BinaryPrimitives.WriteUInt16BigEndian(packet.AsSpan(packet.Length - 3),
            Crc16.Calculate(packet.AsSpan(5, packet.Length - 8)));
        packet[^1] = ProtocolConstants.Tail;
        return packet;
    }

    private static async Task<byte[]> ReadFrameAsync(NetworkStream stream)
    {
        var header = new byte[5];
        await stream.ReadExactlyAsync(header);
        var length = BinaryPrimitives.ReadUInt16BigEndian(header.AsSpan(3));
        Assert.InRange(length, 10, ushort.MaxValue);
        var frame = new byte[length];
        header.CopyTo(frame, 0);
        await stream.ReadExactlyAsync(frame.AsMemory(header.Length));
        return frame;
    }

    private static async Task<string> WaitForSentAttemptAsync(HttpClient http, long requestId)
    {
        var deadline = DateTimeOffset.UtcNow.AddSeconds(5);
        string? lastBody = null;
        while (DateTimeOffset.UtcNow < deadline)
        {
            using var response = await http.GetAsync($"/api/requests/{requestId}");
            Assert.Equal(HttpStatusCode.OK, response.StatusCode);
            lastBody = await response.Content.ReadAsStringAsync();
            using var json = JsonDocument.Parse(lastBody);
            var attempts = json.RootElement.GetProperty("attempts");
            if (attempts.GetArrayLength() == 1 &&
                attempts[0].GetProperty("outcome").GetString() == "Sent")
                return lastBody;

            await Task.Delay(50);
        }

        throw new Xunit.Sdk.XunitException(
            $"The TCP write did not reach the Sent state within 5 seconds. Last tracking response: {lastBody}");
    }

    private static async Task<string> WaitForCommandStatusAsync(
        HttpClient http,
        long requestId,
        string expectedStatus,
        TimeSpan? timeout = null)
    {
        var deadline = DateTimeOffset.UtcNow + (timeout ?? TimeSpan.FromSeconds(5));
        string? lastBody = null;
        while (DateTimeOffset.UtcNow < deadline)
        {
            using var response = await http.GetAsync($"/api/requests/{requestId}");
            Assert.Equal(HttpStatusCode.OK, response.StatusCode);
            lastBody = await response.Content.ReadAsStringAsync();
            using var json = JsonDocument.Parse(lastBody);
            if (json.RootElement.GetProperty("status").GetString() == expectedStatus)
                return lastBody;

            await Task.Delay(50);
        }

        throw new Xunit.Sdk.XunitException(
            $"The command did not reach {expectedStatus} within {timeout ?? TimeSpan.FromSeconds(5)}. Last tracking response: {lastBody}");
    }

    private static async Task<DeviceCommandAttempt> WaitForAttemptOutcomeAsync(
        DbContextOptions<WaterMeterDbContext> options,
        long requestId,
        string outcome)
    {
        var deadline = DateTimeOffset.UtcNow.AddSeconds(5);
        while (DateTimeOffset.UtcNow < deadline)
        {
            await using var db = new WaterMeterDbContext(options);
            var attempt = await db.DeviceCommandAttempts.AsNoTracking()
                .SingleOrDefaultAsync(item => item.DeviceCommandLogId == requestId);
            if (attempt?.Outcome == outcome)
                return attempt;
            await Task.Delay(50);
        }

        throw new Xunit.Sdk.XunitException($"Command attempt did not reach {outcome} within 5 seconds.");
    }

    private static async Task<bool> IsClosedAsync(NetworkStream stream, TimeSpan timeout)
    {
        using var cancellation = new CancellationTokenSource(timeout);
        try
        {
            await stream.ReadExactlyAsync(new byte[1], cancellation.Token);
            return false;
        }
        catch (EndOfStreamException)
        {
            return true;
        }
        catch (IOException)
        {
            return true;
        }
    }

    private static int GetFreePort()
    {
        using var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        return ((IPEndPoint)listener.LocalEndpoint).Port;
    }

    private static MeterFrame ParseSingleFrame(FrameParser parser, byte[] raw)
    {
        var buffer = new ReadOnlySequence<byte>(raw);
        Assert.True(parser.TryParse(ref buffer, out var frame, out _));
        Assert.Equal(0, buffer.Length);
        return Assert.IsType<MeterFrame>(frame);
    }

    private static string RequiredEnvironment(string name) =>
        Environment.GetEnvironmentVariable(name) is { Length: > 0 } value
            ? value
            : throw new InvalidOperationException($"Required test environment variable {name} is missing.");

    private static void ValidateTestEnvironment(
        string connectionString,
        string httpBase,
        string tcpHost,
        int tcpPort,
        string aesKey,
        string username,
        string password,
        string apiKey,
        string adminApiKey,
        string firmwareRoot)
    {
        var database = new NpgsqlConnectionStringBuilder(connectionString);
        Assert.Contains(database.Host, new[] { "127.0.0.1", "postgres-test" });
        Assert.Equal(database.Host == "127.0.0.1" ? 55432 : 5432, database.Port);
        Assert.Equal("mdm_test", database.Database);
        Assert.Equal("mdm_test", database.Username);
        Assert.Equal("mdm_test_only_password", database.Password);

        var api = new Uri(httpBase);
        Assert.Equal("http", api.Scheme);
        Assert.Contains(api.Host, new[] { "127.0.0.1", "worker-test" });
        Assert.Equal(api.Host == "127.0.0.1" ? 25080 : 5080, api.Port);
        Assert.Contains(tcpHost, new[] { "127.0.0.1", "worker-test" });
        Assert.Equal(tcpHost == "127.0.0.1" ? 25502 : 502, tcpPort);
        Assert.Equal("676F6C64636172643030323530323533", aesKey);
        Assert.Equal("test-admin", username);
        Assert.Equal("test-only-password", password);
        Assert.Equal("test-only-api-key", apiKey);
        Assert.Equal("test-only-admin-api-key", adminApiKey);
        Assert.Equal("/var/lib/water-meter/firmware", firmwareRoot);
    }

    private static void ValidateTestDatabase(string connectionString, string aesKey)
    {
        var database = new NpgsqlConnectionStringBuilder(connectionString);
        Assert.Contains(database.Host, new[] { "127.0.0.1", "postgres-test" });
        Assert.Equal(database.Host == "127.0.0.1" ? 55432 : 5432, database.Port);
        Assert.Equal("mdm_test", database.Database);
        Assert.Equal("mdm_test", database.Username);
        Assert.Equal("mdm_test_only_password", database.Password);
        Assert.Equal("676F6C64636172643030323530323533", aesKey);
    }

    private sealed class PartialWriteFailureStream : Stream
    {
        private readonly Stream _inner;
        private readonly int _bytesBeforeFailure;
        private readonly Func<bool> _shouldFail;
        private int _hasFailed;

        public PartialWriteFailureStream(Stream inner, int bytesBeforeFailure, Func<bool> shouldFail)
        {
            _inner = inner;
            _bytesBeforeFailure = bytesBeforeFailure;
            _shouldFail = shouldFail;
        }

        public override bool CanRead => false;
        public override bool CanSeek => false;
        public override bool CanWrite => true;
        public override long Length => throw new NotSupportedException();
        public override long Position { get => throw new NotSupportedException(); set => throw new NotSupportedException(); }
        public override void Flush() => _inner.Flush();
        public override Task FlushAsync(CancellationToken cancellationToken) => _inner.FlushAsync(cancellationToken);
        public override int Read(byte[] buffer, int offset, int count) => throw new NotSupportedException();
        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
        public override void SetLength(long value) => throw new NotSupportedException();
        public override void Write(byte[] buffer, int offset, int count) =>
            Write(buffer.AsSpan(offset, count));

        public override void Write(ReadOnlySpan<byte> buffer)
        {
            if (_shouldFail() && Interlocked.Exchange(ref _hasFailed, 1) == 0)
            {
                _inner.Write(buffer[..Math.Min(_bytesBeforeFailure, buffer.Length)]);
                throw new IOException("Injected TCP failure after a partial frame write.");
            }

            _inner.Write(buffer);
        }

        public override Task WriteAsync(byte[] buffer, int offset, int count, CancellationToken cancellationToken) =>
            WriteAsync(buffer.AsMemory(offset, count), cancellationToken).AsTask();

        public override async ValueTask WriteAsync(ReadOnlyMemory<byte> buffer, CancellationToken cancellationToken = default)
        {
            if (_shouldFail() && Interlocked.Exchange(ref _hasFailed, 1) == 0)
            {
                await _inner.WriteAsync(buffer[..Math.Min(_bytesBeforeFailure, buffer.Length)], cancellationToken);
                throw new IOException("Injected TCP failure after a partial frame write.");
            }

            await _inner.WriteAsync(buffer, cancellationToken);
        }
    }
}
