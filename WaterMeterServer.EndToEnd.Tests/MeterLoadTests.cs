using System.Diagnostics;
using System.Globalization;
using System.Net.Http.Headers;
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
    public async Task Configured_meter_cohort_connects_and_persists_expected_telemetry_reports()
    {
        var connectionString = Required("TEST_DATABASE_CONNECTION_STRING");
        var tcpHost = Required("TEST_WORKER_TCP_HOST");
        var tcpPort = int.Parse(Required("TEST_WORKER_TCP_PORT"));
        var aesKey = Required("TEST_WORKER_AES_KEY");
        var spoolRoot = Required("TEST_WORKER_SPOOL_ROOT");
        var workerHttpBaseUrl = Required("TEST_WORKER_HTTP_BASE_URL");
        var workerMetricsToken = Required("TEST_WORKER_METRICS_TOKEN");
        if (!connectionString.Contains("Host=postgres-test", StringComparison.OrdinalIgnoreCase) ||
            !connectionString.Contains("Database=mdm_test", StringComparison.OrdinalIgnoreCase) ||
            !connectionString.Contains("Username=mdm_test", StringComparison.OrdinalIgnoreCase) ||
            !connectionString.Contains("Password=mdm_test_only_password", StringComparison.Ordinal) ||
            tcpHost != "worker-test" || tcpPort != 502 || aesKey != "676F6C64636172643030323530323533" ||
            workerHttpBaseUrl != "http://worker-test:5080" ||
            workerMetricsToken != "test-only-metrics-scrape-token-32-bytes")
            throw new InvalidOperationException("Meter load test only accepts the dedicated local Docker test environment.");

        int meterCount = ReadLoadSetting("TEST_METER_LOAD_METER_COUNT", 5000, 1000, 5000);
        int mixedRateDurationSeconds = ReadLoadSetting("TEST_METER_LOAD_DURATION_SECONDS", 20, 20, 180);
        int loadTimeoutSeconds = ReadLoadSetting("TEST_METER_LOAD_TIMEOUT_SECONDS", 300, 60, 900);
        int fastCadenceSeconds = ReadLoadSetting("TEST_METER_LOAD_FAST_CADENCE_SECONDS", 5, 1, 60);
        int mediumCadenceSeconds = ReadLoadSetting("TEST_METER_LOAD_MEDIUM_CADENCE_SECONDS", 10, 1, 60);
        int slowCadenceSeconds = ReadLoadSetting("TEST_METER_LOAD_SLOW_CADENCE_SECONDS", 20, 1, 120);
        int fastMeterCount = ReadLoadSetting(
            "TEST_METER_LOAD_FAST_METER_COUNT", Math.Min(1000, meterCount), 0, meterCount);
        int mediumMeterCount = ReadLoadSetting(
            "TEST_METER_LOAD_MEDIUM_METER_COUNT", Math.Min(1500, meterCount - fastMeterCount),
            0, meterCount - fastMeterCount);
        int slowMeterCount = meterCount - fastMeterCount - mediumMeterCount;
        int parallelHandshakes = ReadLoadSetting("TEST_METER_LOAD_PARALLEL_HANDSHAKES", 40, 1, 100);
        int parallelReports = ReadLoadSetting("TEST_METER_LOAD_PARALLEL_REPORTS", 250, 1, 1000);
        if (mixedRateDurationSeconds % fastCadenceSeconds != 0 ||
            mixedRateDurationSeconds % mediumCadenceSeconds != 0 ||
            mixedRateDurationSeconds % slowCadenceSeconds != 0)
        {
            throw new InvalidOperationException(
                "Load duration must be divisible by each configured report cadence.");
        }
        if (loadTimeoutSeconds <= mixedRateDurationSeconds)
            throw new InvalidOperationException("Load-test timeout must exceed the mixed-rate duration.");
        int expectedReportCount = meterCount +
            fastMeterCount * (mixedRateDurationSeconds / fastCadenceSeconds) +
            mediumMeterCount * (mixedRateDurationSeconds / mediumCadenceSeconds) +
            slowMeterCount * (mixedRateDurationSeconds / slowCadenceSeconds);
        if (expectedReportCount > 100_000)
            throw new InvalidOperationException("This isolated load profile is limited to 100,000 reports per run.");
        // Bound database-heavy handshake bursts; connection count is still verified at 5000.
        int expectedReconnectCount = expectedReportCount - meterCount;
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
        var peakWorkerPoolUsedConnections = 0L;
        var workerPoolMaxConnections = 0L;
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

            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(loadTimeoutSeconds));
            sampleTask = ObserveLoadMetricsAsync(connectionString, spoolRoot, workerHttpBaseUrl,
                workerMetricsToken, sampleCancellation.Token,
                count => UpdateMaximum(ref peakActiveDatabaseConnections, count),
                count => UpdateMaximum(ref peakSpoolQueueDepth, count),
                count => UpdateMaximum(ref peakWorkerPoolUsedConnections, count),
                count => UpdateMaximum(ref workerPoolMaxConnections, count));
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
                                tcpHost, tcpPort, serials[index], aesKey, 256,
                                Math.Min(loadTimeoutSeconds, 300), SimulationScenario.Success);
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
            for (var elapsedSeconds = 1; elapsedSeconds <= mixedRateDurationSeconds; elapsedSeconds++)
            {
                var remaining = TimeSpan.FromSeconds(elapsedSeconds) - Stopwatch.GetElapsedTime(mixedRateStart);
                if (remaining > TimeSpan.Zero)
                    await Task.Delay(remaining, timeout.Token);

                var dueMeters = new List<int>();
                if (elapsedSeconds % fastCadenceSeconds == 0)
                    dueMeters.AddRange(Enumerable.Range(0, fastMeterCount));
                if (elapsedSeconds % mediumCadenceSeconds == 0)
                    dueMeters.AddRange(Enumerable.Range(fastMeterCount, mediumMeterCount));
                if (elapsedSeconds % slowCadenceSeconds == 0)
                    dueMeters.AddRange(Enumerable.Range(fastMeterCount + mediumMeterCount, slowMeterCount));
                if (dueMeters.Count == 0)
                    continue;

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
            while (persisted < expectedReportCount && drainTimer.Elapsed < TimeSpan.FromSeconds(loadTimeoutSeconds))
            {
                try
                {
                    await using var db = new WaterMeterDbContext(options);
                    persisted = await db.TelemetryRecords.CountAsync(
                        record => record.Device.TenantId == tenantId,
                        timeout.Token);
                }
                catch (Exception exception) when (
                    !timeout.IsCancellationRequested && IsTransientDatabaseFailure(exception))
                {
                    await Task.Delay(TimeSpan.FromMilliseconds(250), timeout.Token);
                    continue;
                }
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
                $"fast_meters={fastMeterCount} fast_cadence_seconds={fastCadenceSeconds} " +
                $"medium_meters={mediumMeterCount} medium_cadence_seconds={mediumCadenceSeconds} " +
                $"slow_meters={slowMeterCount} slow_cadence_seconds={slowCadenceSeconds} " +
                $"parallel_handshakes={parallelHandshakes} parallel_reports={parallelReports} " +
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
                $"peak_worker_pool_used={Interlocked.Read(ref peakWorkerPoolUsedConnections)} " +
                $"worker_pool_max={Interlocked.Read(ref workerPoolMaxConnections)} " +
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
                try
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
                catch (Exception exception) when (IsTransientDatabaseFailure(exception))
                {
                    _output.WriteLine("Load-test cleanup left synthetic data for disposable database reset: " +
                        exception.GetType().Name);
                }
            }
        }
    }

    private static string Required(string name) =>
        Environment.GetEnvironmentVariable(name)
        ?? throw new InvalidOperationException($"{name} is required for the isolated load test.");

    private static bool IsTransientDatabaseFailure(Exception exception)
    {
        for (Exception? current = exception; current is not null; current = current.InnerException)
        {
            if (current is NpgsqlException or SocketException or TimeoutException)
                return true;
        }

        return false;
    }

    private static int ReadLoadSetting(string name, int defaultValue, int minimum, int maximum)
    {
        var value = Environment.GetEnvironmentVariable(name);
        if (string.IsNullOrWhiteSpace(value))
            return defaultValue;

        if (!int.TryParse(value, out var parsed) || parsed < minimum || parsed > maximum)
            throw new InvalidOperationException($"{name} must be an integer from {minimum} to {maximum}.");

        return parsed;
    }

    private static async Task ObserveLoadMetricsAsync(
        string connectionString, string spoolRoot, string workerHttpBaseUrl, string workerMetricsToken,
        CancellationToken cancellationToken, Action<long> observeDatabaseConnections,
        Action<long> observeSpoolQueue, Action<long> observeWorkerPoolUsed, Action<long> observeWorkerPoolMax)
    {
        using var http = new HttpClient { BaseAddress = new Uri(workerHttpBaseUrl), Timeout = TimeSpan.FromSeconds(3) };
        NpgsqlConnection? connection = null;
        try
        {
            while (!cancellationToken.IsCancellationRequested)
            {
                try
                {
                    if (connection?.State != System.Data.ConnectionState.Open)
                    {
                        if (connection is not null)
                            await connection.DisposeAsync();
                        connection = new NpgsqlConnection(connectionString);
                        await connection.OpenAsync(cancellationToken);
                    }

                    await using var command = new NpgsqlCommand(
                        "SELECT count(*) FROM pg_stat_activity WHERE datname = current_database() AND backend_type = 'client backend'",
                        connection);
                    observeDatabaseConnections(Convert.ToInt64(await command.ExecuteScalarAsync(cancellationToken)));
                }
                catch (Exception exception) when (
                    !cancellationToken.IsCancellationRequested && IsTransientDatabaseFailure(exception))
                {
                    if (connection is not null)
                        await connection.DisposeAsync();
                    connection = null;
                }

                observeSpoolQueue(Directory.EnumerateFiles(spoolRoot, "*.json").LongCount());

                using var request = new HttpRequestMessage(HttpMethod.Get, "/metrics");
                request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", workerMetricsToken);
                using var response = await http.SendAsync(request, cancellationToken);
                response.EnsureSuccessStatusCode();
                var metrics = await response.Content.ReadAsStringAsync(cancellationToken);
                if (TryReadMetric(metrics, "db_client_connection_count", "state=\"used\"", out var used))
                    observeWorkerPoolUsed(used);
                if (TryReadMetric(metrics, "db_client_connection_max", null, out var max))
                    observeWorkerPoolMax(max);

                await Task.Delay(TimeSpan.FromMilliseconds(250), cancellationToken);
            }
        }
        finally
        {
            if (connection is not null)
                await connection.DisposeAsync();
        }
    }

    private static bool TryReadMetric(string exposition, string metricSuffix, string? labelFilter, out long value)
    {
        foreach (var line in exposition.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            var valueSeparator = line.LastIndexOf(' ');
            if (valueSeparator < 0)
                continue;
            var nameAndLabels = line[..valueSeparator];
            var labelsStart = nameAndLabels.IndexOf('{');
            var name = labelsStart < 0 ? nameAndLabels : nameAndLabels[..labelsStart];
            if (!name.EndsWith(metricSuffix, StringComparison.OrdinalIgnoreCase) ||
                (labelFilter is not null && !nameAndLabels.Contains(labelFilter, StringComparison.Ordinal)))
                continue;
            if (double.TryParse(line[(valueSeparator + 1)..], NumberStyles.Float,
                    CultureInfo.InvariantCulture, out var parsed) && parsed >= 0 && parsed <= long.MaxValue)
            {
                value = (long)Math.Round(parsed);
                return true;
            }
        }

        value = 0;
        return false;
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
