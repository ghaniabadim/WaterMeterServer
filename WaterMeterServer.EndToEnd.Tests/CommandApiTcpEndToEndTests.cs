using System.Buffers;
using System.Buffers.Binary;
using System.Net;
using System.Net.Sockets;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using NodaTime;
using Npgsql;
using WaterMeterServer.Domain.Constants;
using WaterMeterServer.Domain.Entities;
using WaterMeterServer.Infrastructure.Persistence;
using WaterMeterServer.Infrastructure.Security;
using WaterMeterServer.Protocol;

namespace WaterMeterServer.EndToEnd.Tests;

public sealed class CommandApiTcpEndToEndTests
{
    private const string HandshakeHex = "680500003A01017EDFFC051800D1BA253D8199ABB21EDC11CD2B2D8E03FBB8F45B7815CA66C7077E28404F0B9FA99503CEE6EE31696BDAE34416";

    [Fact]
    public async Task Authenticated_api_command_is_tracked_after_meter_disconnects_after_write()
    {
        var connectionString = RequiredEnvironment("TEST_DATABASE_CONNECTION_STRING");
        var httpBase = RequiredEnvironment("TEST_WORKER_HTTP_BASE_URL");
        var tcpHost = RequiredEnvironment("TEST_WORKER_TCP_HOST");
        var tcpPort = int.Parse(RequiredEnvironment("TEST_WORKER_TCP_PORT"));
        var aesKey = RequiredEnvironment("TEST_WORKER_AES_KEY");
        var username = RequiredEnvironment("TEST_WORKER_USERNAME");
        var password = RequiredEnvironment("TEST_WORKER_PASSWORD");
        ValidateTestEnvironment(connectionString, httpBase, tcpHost, tcpPort, aesKey, username, password);

        var crypto = new AesCryptoService(aesKey);
        var parser = new FrameParser(crypto);
        var handshake = ParseSingleFrame(parser, Convert.FromHexString(HandshakeHex));
        var meterId = Utils.BcdToString(handshake.DecryptedData.AsSpan(3, 6))[..12];
        const string otherMeterId = "000000000099";
        var options = new DbContextOptionsBuilder<WaterMeterDbContext>()
            .UseNpgsql(connectionString, db => db.UseNodaTime())
            .Options;
        long otherRequestId;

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

            var meter = new Device
            {
                SerialNumber = meterId,
                Status = (short)DeviceStatus.Active,
                TenantId = tenant.Id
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
            await db.SaveChangesAsync();
            otherRequestId = foreignRequest.Id;
        }

        using var http = new HttpClient { BaseAddress = new Uri(httpBase) };
        using var tcp = new TcpClient();
        try
        {
            using var login = await http.PostAsJsonAsync("/api/auth/login", new { username, password });
            Assert.Equal(HttpStatusCode.OK, login.StatusCode);
            using var loginJson = JsonDocument.Parse(await login.Content.ReadAsStringAsync());
            var token = loginJson.RootElement.GetProperty("accessToken").GetString();
            Assert.False(string.IsNullOrWhiteSpace(token));
            http.DefaultRequestHeaders.Authorization = new("Bearer", token);
            http.DefaultRequestHeaders.Add("Idempotency-Key", $"e2e-{Guid.NewGuid():N}");

            using (var metersResponse = await http.GetAsync("/api/meters"))
            {
                Assert.Equal(HttpStatusCode.OK, metersResponse.StatusCode);
                using var metersJson = JsonDocument.Parse(await metersResponse.Content.ReadAsStringAsync());
                var serials = metersJson.RootElement.EnumerateArray()
                    .Select(item => item.GetProperty("serialNumber").GetString())
                    .ToArray();
                Assert.Contains(meterId, serials);
                Assert.DoesNotContain(otherMeterId, serials);
            }

            using (var foreignMeterRequests = await http.GetAsync($"/api/meters/{otherMeterId}/requests"))
                Assert.Equal(HttpStatusCode.NotFound, foreignMeterRequests.StatusCode);
            using (var foreignRequest = await http.GetAsync($"/api/requests/{otherRequestId}"))
                Assert.Equal(HttpStatusCode.NotFound, foreignRequest.StatusCode);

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

            await tcp.ConnectAsync(tcpHost, tcpPort);
            var stream = tcp.GetStream();
            await stream.WriteAsync(Convert.FromHexString(HandshakeHex));
            var handshakeResponse = ParseSingleFrame(parser, await ReadFrameAsync(stream));
            Assert.Equal(ProtocolConstants.TypeHandshake, handshakeResponse.Type);
            Assert.Equal((ushort)0, BinaryPrimitives.ReadUInt16BigEndian(handshakeResponse.DecryptedData.AsSpan(20, 2)));
            var sessionId = BinaryPrimitives.ReadUInt32BigEndian(handshakeResponse.DecryptedData.AsSpan(22, 4));
            Assert.NotEqual(0u, sessionId);

            // An empty, valid report closes the initial reporting phase and prompts the queued command.
            await stream.WriteAsync(BuildEmptyReport(crypto, sessionId, mid: 1, frameNumber: 1));
            var commandFrame = ParseSingleFrame(parser, await ReadFrameAsync(stream));
            Assert.Equal(ProtocolConstants.TypeTransport, commandFrame.Type);
            Assert.Equal(ProtocolConstants.ControlDistribution, commandFrame.ControlCode);
            Assert.Equal(ProtocolConstants.FunCodeReadData, commandFrame.DecryptedData[8]);
            Assert.Equal(0x70DA, BinaryPrimitives.ReadUInt16BigEndian(commandFrame.DecryptedData.AsSpan(12, 2)));
            tcp.Dispose(); // The meter has received the complete command but disconnects before responding.

            using var trackingJson = JsonDocument.Parse(await WaitForSentAttemptAsync(http, requestId));
            Assert.Equal("Pending", trackingJson.RootElement.GetProperty("status").GetString());
            Assert.Equal(1, trackingJson.RootElement.GetProperty("attemptCount").GetInt32());
            var attempts = trackingJson.RootElement.GetProperty("attempts");
            Assert.Equal(1, attempts.GetArrayLength());
            Assert.Equal("Sent", attempts[0].GetProperty("outcome").GetString());
            Assert.Equal(sessionId, attempts[0].GetProperty("sessionId").GetUInt32());
        }
        finally
        {
            tcp.Dispose();
            await using var db = new WaterMeterDbContext(options);
            await db.Devices.Where(device => device.SerialNumber == meterId || device.SerialNumber == otherMeterId)
                .ExecuteDeleteAsync();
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
        string password)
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
    }
}
