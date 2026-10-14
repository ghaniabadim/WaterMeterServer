using System.Diagnostics;
using System.Net.Sockets;
using Microsoft.EntityFrameworkCore;
using NodaTime;
using Npgsql;
using WaterMeterServer.Domain.Entities;
using WaterMeterServer.FotaSimulator;
using WaterMeterServer.Infrastructure.Persistence;
using Xunit.Abstractions;

namespace WaterMeterServer.EndToEnd.Tests;

public sealed class MeterLoadFactAttribute : FactAttribute
{
    public MeterLoadFactAttribute()
    {
        if (!string.Equals(Environment.GetEnvironmentVariable("RUN_METER_LOAD_TESTS"), "true",
                StringComparison.OrdinalIgnoreCase))
            Skip = "Opt in with RUN_METER_LOAD_TESTS=true in the isolated load-test Compose project.";
    }
}

public sealed class MeterLoadTests
{
    private readonly ITestOutputHelper _output;

    public MeterLoadTests(ITestOutputHelper output) => _output = output;

    [MeterLoadFact]
    [Trait("Category", "Load")]
    public async Task Five_thousand_simulated_meters_connect_and_persist_one_telemetry_report_each()
    {
        var connectionString = Required("TEST_DATABASE_CONNECTION_STRING");
        var tcpHost = Required("TEST_WORKER_TCP_HOST");
        var tcpPort = int.Parse(Required("TEST_WORKER_TCP_PORT"));
        var aesKey = Required("TEST_WORKER_AES_KEY");
        var spoolRoot = Required("TEST_WORKER_SPOOL_ROOT");
        if (!connectionString.Contains("Host=postgres-test", StringComparison.OrdinalIgnoreCase) ||
            !connectionString.Contains("Database=mdm_test", StringComparison.OrdinalIgnoreCase) ||
            !connectionString.Contains("Username=mdm_test", StringComparison.OrdinalIgnoreCase) ||
            !connectionString.Contains("Password=mdm_test_only_password", StringComparison.Ordinal) ||
            tcpHost != "worker-test" || tcpPort != 502 || aesKey != "676F6C64636172643030323530323533")
            throw new InvalidOperationException("Meter load test only accepts the dedicated local Docker test environment.");

        const int meterCount = 5000;
        const int mixedRateDurationSeconds = 20;
        const int expectedReportCount = 14500;
        // Bound database-heavy handshake bursts; connection count is still verified at 5000.
        const int parallelHandshakes = 40;
        const int parallelReports = 250;
        const int timeoutSeconds = 300;
        const int expectedReconnectCount = expectedReportCount - meterCount;
        var options = new DbContextOptionsBuilder<WaterMeterDbContext>()
            .UseNpgsql(connectionString, db => db.UseNodaTime())
            .Options;
        var prefix = Random.Shared.Next(100_000, 999_999).ToString(System.Globalization.CultureInfo.InvariantCulture);
        var serials = Enumerable.Range(0, meterCount)
            .Select(index => prefix + index.ToString("D6", System.Globalization.CultureInfo.InvariantCulture))
            .ToArray();
        var clients = new TcpClient?[meterCount];
        var simulators = new FotaTerminalSimulator?[meterCount];
        var handshakeLatencies = new double[meterCount];
        var reportSendLatencies = new double[expectedReportCount];
        var lastReportLatencySlot = meterCount - 1;
        var repeatHandshakeLatencies = new double[expectedReconnectCount];
        var lastRepeatHandshakeSlot = -1;
        var peakActiveDatabaseConnections = 0L;
        var peakSpoolQueueDepth = 0L;
        var sampleCancellation = new CancellationTokenSource();
        Task? sampleTask = null;
        long tenantId = 0;
        var seeded = false;

        try
        {
            await using (var db = new WaterMeterDbContext(options))
            {
                await db.Database.MigrateAsync();
                var staleLoadTenantIds = await db.Tenants.AsNoTracking()
                    .Where(existing => existing.Code.StartsWith("load-"))
                    .Select(existing => existing.Id)
                    .ToArrayAsync();
                if (staleLoadTenantIds.Length > 0)
                {
                    await db.Devices.Where(device => device.TenantId.HasValue &&
                        staleLoadTenantIds.Contains(device.TenantId.Value)).ExecuteDeleteAsync();
                    await db.Tenants.Where(existing => staleLoadTenantIds.Contains(existing.Id)).ExecuteDeleteAsync();
                }
                var tenant = new Tenant
                {
                    Name = "Isolated 5000 meter load test",
                    Code = $"load-{Guid.NewGuid():N}",
                    Status = TenantStatus.Active
                };
                db.Tenants.Add(tenant);
                await db.SaveChangesAsync();
                tenantId = tenant.Id;

                for (var offset = 0; offset < meterCount; offset += 500)
                {
                    db.Devices.AddRange(serials.Skip(offset).Take(500).Select(serial => new Device
                    {
                        SerialNumber = serial,
                        Status = (short)DeviceStatus.Active,
                        TenantId = tenantId
                    }));
                    await db.SaveChangesAsync();
                }
                seeded = true;
            }

            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(timeoutSeconds));
            sampleTask = ObserveLoadMetricsAsync(connectionString, spoolRoot, sampleCancellation.Token,
                count => UpdateMaximum(ref peakActiveDatabaseConnections, count),
                count => UpdateMaximum(ref peakSpoolQueueDepth, count));
            var handshakeTimer = Stopwatch.StartNew();
            using (var gate = new SemaphoreSlim(parallelHandshakes))
            {
                try
                {
                    await Parallel.ForEachAsync(Enumerable.Range(0, meterCount),
                        new ParallelOptions { MaxDegreeOfParallelism = parallelHandshakes, CancellationToken = timeout.Token },
                        async (index, cancellationToken) =>
                        {
                            var simulatorOptions = SimulatorOptions.Create(
                                tcpHost, tcpPort, serials[index], aesKey, 256, timeoutSeconds, SimulationScenario.Success);
                            var simulator = new FotaTerminalSimulator(simulatorOptions, _ => { });
                            await gate.WaitAsync(cancellationToken);
                            try
                            {
                                var started = Stopwatch.GetTimestamp();
                                clients[index] = await simulator.OpenLoadConnectionAsync(cancellationToken);
                                simulators[index] = simulator;
                                handshakeLatencies[index] = Stopwatch.GetElapsedTime(started).TotalMilliseconds;
                            }
                            finally { gate.Release(); }
                        });
                }
                catch
                {
                    handshakeTimer.Stop();
                    Console.WriteLine($"LOAD_FAILURE handshakes={clients.Count(client => client is not null)} " +
                        $"expected={meterCount} elapsed_seconds={handshakeTimer.Elapsed.TotalSeconds:F2}");
                    throw;
                }
            }
            handshakeTimer.Stop();
            var simultaneousHandshakeSessions = clients.Count(client => client is not null);

            var reportTimer = Stopwatch.StartNew();
            await Parallel.ForEachAsync(Enumerable.Range(0, meterCount),
                new ParallelOptions { MaxDegreeOfParallelism = parallelReports, CancellationToken = timeout.Token },
                async (index, cancellationToken) =>
                {
                    var started = Stopwatch.GetTimestamp();
                    await simulators[index]!.SendLoadTelemetryAsync(clients[index]!, cancellationToken);
                    reportSendLatencies[index] = Stopwatch.GetElapsedTime(started).TotalMilliseconds;
                });

            var mixedRateStart = Stopwatch.GetTimestamp();
            for (var elapsedSeconds = 5; elapsedSeconds <= mixedRateDurationSeconds; elapsedSeconds += 5)
            {
                var remaining = TimeSpan.FromSeconds(elapsedSeconds) - Stopwatch.GetElapsedTime(mixedRateStart);
                if (remaining > TimeSpan.Zero)
                    await Task.Delay(remaining, timeout.Token);

                var dueMeters = Enumerable.Range(0, meterCount).Where(index =>
                    index < 1000 ||
                    (elapsedSeconds % 10 == 0 && index is >= 1000 and < 2500) ||
                    (elapsedSeconds == 20 && index >= 2500)).ToArray();
                await Parallel.ForEachAsync(dueMeters,
                    new ParallelOptions { MaxDegreeOfParallelism = parallelHandshakes, CancellationToken = timeout.Token },
                    async (index, cancellationToken) =>
                    {
                        // The server closes a completed reporting cycle; scheduled periods reconnect each meter.
                        clients[index]!.Dispose();
                        var handshakeStarted = Stopwatch.GetTimestamp();
                        clients[index] = await simulators[index]!.OpenLoadConnectionAsync(cancellationToken);
                        var handshakeSlot = Interlocked.Increment(ref lastRepeatHandshakeSlot);
                        repeatHandshakeLatencies[handshakeSlot] =
                            Stopwatch.GetElapsedTime(handshakeStarted).TotalMilliseconds;
                    });

                await Parallel.ForEachAsync(dueMeters,
                    new ParallelOptions { MaxDegreeOfParallelism = parallelReports, CancellationToken = timeout.Token },
                    async (index, cancellationToken) =>
                    {
                        var started = Stopwatch.GetTimestamp();
                        await simulators[index]!.SendLoadTelemetryAsync(clients[index]!, cancellationToken);
                        var slot = Interlocked.Increment(ref lastReportLatencySlot);
                        reportSendLatencies[slot] = Stopwatch.GetElapsedTime(started).TotalMilliseconds;
                    });
            }
            var mixedRateElapsedSeconds = Stopwatch.GetElapsedTime(mixedRateStart).TotalSeconds;

            var persisted = 0;
            var drainTimer = Stopwatch.StartNew();
            while (persisted < expectedReportCount && drainTimer.Elapsed < TimeSpan.FromSeconds(timeoutSeconds))
            {
                await using var db = new WaterMeterDbContext(options);
                persisted = await db.TelemetryRecords.CountAsync(
                    record => record.Device.TenantId == tenantId,
                    timeout.Token);
                if (persisted < meterCount)
                    await Task.Delay(TimeSpan.FromMilliseconds(250), timeout.Token);
            }
            reportTimer.Stop();
            drainTimer.Stop();
            sampleCancellation.Cancel();
            if (sampleTask is not null)
            {
                try { await sampleTask; }
                catch (OperationCanceledException) { }
            }

            Assert.Equal(meterCount, simultaneousHandshakeSessions);
            Assert.Equal(expectedReportCount, persisted);
            double[] ingestLatencies;
            await using (var db = new WaterMeterDbContext(options))
            {
                var times = await db.TelemetryRecords.AsNoTracking()
                    .Where(record => record.Device.TenantId == tenantId)
                    .Select(record => new { record.RecordedAt, record.TerminalTime })
                    .ToListAsync();
                ingestLatencies = times.Select(record =>
                        (record.RecordedAt - record.TerminalTime).ToTimeSpan().TotalMilliseconds)
                    .ToArray();
            }
            _output.WriteLine(
                $"LOAD_RESULT meters={meterCount} peak_connections={simultaneousHandshakeSessions} " +
                $"handshakes_per_second={meterCount / handshakeTimer.Elapsed.TotalSeconds:F1} " +
                $"handshake_p50_ms={Percentile(handshakeLatencies, 0.50):F1} handshake_p95_ms={Percentile(handshakeLatencies, 0.95):F1} " +
                $"mixed_rate_target_seconds={mixedRateDurationSeconds} mixed_rate_elapsed_seconds={mixedRateElapsedSeconds:F1} " +
                $"reports_expected={expectedReportCount} " +
                $"reconnect_handshakes={expectedReconnectCount} " +
                $"reconnect_handshakes_per_second={expectedReconnectCount / mixedRateElapsedSeconds:F1} " +
                $"reconnect_handshake_p50_ms={Percentile(repeatHandshakeLatencies, 0.50):F1} " +
                $"reconnect_handshake_p95_ms={Percentile(repeatHandshakeLatencies, 0.95):F1} " +
                $"reports_sent_per_second={expectedReportCount / reportTimer.Elapsed.TotalSeconds:F1} " +
                $"report_cycle_p50_ms={Percentile(reportSendLatencies, 0.50):F1} report_cycle_p95_ms={Percentile(reportSendLatencies, 0.95):F1} " +
                $"reports_persisted_per_second={expectedReportCount / (reportTimer.Elapsed.TotalSeconds + drainTimer.Elapsed.TotalSeconds):F1} " +
                $"ingest_p50_ms={Percentile(ingestLatencies, 0.50):F1} ingest_p95_ms={Percentile(ingestLatencies, 0.95):F1} " +
                $"persistence_seconds={drainTimer.Elapsed.TotalSeconds:F2} " +
                $"peak_db_connections={Interlocked.Read(ref peakActiveDatabaseConnections)} " +
                $"peak_spool_queue={Interlocked.Read(ref peakSpoolQueueDepth)} errors=0 error_rate=0.0000");
        }
        finally
        {
            sampleCancellation.Cancel();
            if (sampleTask is not null)
            {
                try { await sampleTask; }
                catch (OperationCanceledException) { }
            }
            sampleCancellation.Dispose();
            foreach (var client in clients)
                client?.Dispose();

            if (seeded)
            {
                await using var db = new WaterMeterDbContext(options);
                var persistedCount = await db.TelemetryRecords.CountAsync(
                    record => record.Device.TenantId == tenantId);
                if (persistedCount == expectedReportCount)
                {
                    await db.Devices.Where(device => device.TenantId == tenantId).ExecuteDeleteAsync();
                    await db.Tenants.Where(tenant => tenant.Id == tenantId).ExecuteDeleteAsync();
                }
            }
        }
    }

    private static string Required(string name) =>
        Environment.GetEnvironmentVariable(name)
        ?? throw new InvalidOperationException($"{name} is required for the isolated load test.");

    private static async Task ObserveLoadMetricsAsync(
        string connectionString, string spoolRoot, CancellationToken cancellationToken,
        Action<long> observeDatabaseConnections, Action<long> observeSpoolQueue)
    {
        await using var connection = new NpgsqlConnection(connectionString);
        await connection.OpenAsync(cancellationToken);
        while (!cancellationToken.IsCancellationRequested)
        {
            await using (var command = new NpgsqlCommand(
                "SELECT count(*) FROM pg_stat_activity WHERE datname = current_database() AND backend_type = 'client backend'",
                connection))
            {
                observeDatabaseConnections(Convert.ToInt64(await command.ExecuteScalarAsync(cancellationToken)));
            }
            observeSpoolQueue(Directory.EnumerateFiles(spoolRoot, "*.json").LongCount());
            await Task.Delay(TimeSpan.FromMilliseconds(250), cancellationToken);
        }
    }

    private static void UpdateMaximum(ref long maximum, long value)
    {
        var observed = Interlocked.Read(ref maximum);
        while (value > observed)
        {
            var previous = Interlocked.CompareExchange(ref maximum, value, observed);
            if (previous == observed)
                return;
            observed = previous;
        }
    }

    private static double Percentile(double[] values, double percentile)
    {
        if (values.Length == 0) return 0;
        var sorted = values.Order().ToArray();
        var index = Math.Clamp((int)Math.Ceiling(percentile * sorted.Length) - 1, 0, sorted.Length - 1);
        return sorted[index];
    }
}
