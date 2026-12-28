using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using NodaTime;
using NodaTime.Text;
using Microsoft.Extensions.Logging;
using WaterMeterServer.Domain.Entities;
using WaterMeterServer.Domain.Interfaces;
using System.Diagnostics.Metrics;

namespace WaterMeterServer.Infrastructure.Buffering;

// Single consumer. Reading leases records; acknowledgement follows the database commit.
public sealed class DurableTelemetryBuffer : ITelemetryBuffer, IDisposable
{
    private static readonly Meter Metrics = new("WaterMeterServer.TelemetrySpool", "1.0.0");
    private static readonly Counter<long> RejectedCounter = Metrics.CreateCounter<long>("telemetry.spool.rejected");
    private readonly string _directory;
    private readonly long _maximumBytes;
    private readonly string _quarantineDirectory;
    private readonly SemaphoreSlim _gate = new(1, 1);
    private readonly DurableSpoolFileIndex _index;
    private readonly FileStream _owner;
    private readonly ILogger<DurableTelemetryBuffer>? _logger;
    private long _quarantinedBytes;
    private long _quarantinedRecords;

    public DurableTelemetryBuffer(string directory, long maximumBytes = 268435456,
        ILogger<DurableTelemetryBuffer>? logger = null)
    {
        if (maximumBytes <= 0) throw new ArgumentOutOfRangeException(nameof(maximumBytes));
        _directory = Path.GetFullPath(directory);
        _maximumBytes = maximumBytes;
        _logger = logger;
        _quarantineDirectory = Path.Combine(_directory, "quarantine");
        Directory.CreateDirectory(_directory);
        Directory.CreateDirectory(_quarantineDirectory);
        _owner = new FileStream(Path.Combine(_directory, ".owner"), FileMode.OpenOrCreate,
            FileAccess.ReadWrite, FileShare.None);
        // A temporary file is never acknowledged as accepted. It can only be left by a
        // process crash before the atomic rename, so it is safe to remove at startup.
        foreach (var temporary in Directory.EnumerateFiles(_directory, "*.json.tmp"))
            File.Delete(temporary);
        _index = new DurableSpoolFileIndex(Directory.EnumerateFiles(_directory, "*.json"));
        var quarantinedFiles = Directory.EnumerateFiles(_quarantineDirectory, "*.json").ToArray();
        _quarantinedRecords = quarantinedFiles.Length;
        _quarantinedBytes = quarantinedFiles.Sum(file => new FileInfo(file).Length);
        Metrics.CreateObservableGauge("telemetry.spool.records", () => _index.Count);
        Metrics.CreateObservableGauge("telemetry.spool.bytes", () => _index.UsedBytes, "By");
        Metrics.CreateObservableGauge("telemetry.spool.oldest.age", () => _index.OldestAgeSeconds(DateTime.UtcNow), "s");
        Metrics.CreateObservableGauge("telemetry.spool.quarantined.records", () => Interlocked.Read(ref _quarantinedRecords));
        Metrics.CreateObservableGauge("telemetry.spool.quarantined.bytes", () => Interlocked.Read(ref _quarantinedBytes), "By");
    }

    public async ValueTask PushRecordAsync(TelemetryRecord record)
    {
        var bytes = JsonSerializer.SerializeToUtf8Bytes(Envelope.From(record));
        await _gate.WaitAsync();
        try
        {
            var path = PathFor(record);
            if (File.Exists(path))
            {
                var existing = JsonSerializer.Deserialize<Envelope>(await File.ReadAllBytesAsync(path));
                var expected = Envelope.From(record);
                if (existing is null || existing.Values is null || existing.DeviceId != record.DeviceId ||
                    !StringComparer.Ordinal.Equals(existing.ReportId, record.ReportId) ||
                    !StringComparer.Ordinal.Equals(existing.TerminalTime, expected.TerminalTime) ||
                    !existing.Values.AsSpan().SequenceEqual(expected.Values))
                    throw new InvalidDataException("A telemetry spool key is already present with different content.");
                DurableDirectorySync.Flush(_directory);
                if (!_index.Contains(path))
                    _index.Add(path, new FileInfo(path).Length, File.GetCreationTimeUtc(path));
                return;
            }
            if (bytes.Length > _maximumBytes - _index.UsedBytes - Interlocked.Read(ref _quarantinedBytes))
            {
                RejectedCounter.Add(1);
                throw new IOException("Telemetry spool capacity reached; record was not accepted.");
            }
            var temporary = path + ".tmp";
            try
            {
                using (var stream = new FileStream(temporary, FileMode.Create, FileAccess.Write, FileShare.None))
                {
                    await stream.WriteAsync(bytes);
                    stream.Flush(flushToDisk: true);
                }
                File.Move(temporary, path);
                DurableDirectorySync.Flush(_directory);
                _index.Add(path, bytes.Length, File.GetCreationTimeUtc(path));
            }
            finally
            {
                if (File.Exists(temporary)) File.Delete(temporary);
            }
        }
        finally { _gate.Release(); }
    }

    public async Task<TelemetryRecord[]> PopRecordsAsync(int maxCount, CancellationToken stoppingToken)
    {
        if (maxCount <= 0) throw new ArgumentOutOfRangeException(nameof(maxCount));
        while (true)
        {
            stoppingToken.ThrowIfCancellationRequested();
            await _gate.WaitAsync(stoppingToken);
            try
            {
                var files = _index.GetOldestPaths(maxCount);
                if (files.Length > 0)
                {
                    var records = new List<TelemetryRecord>();
                    foreach (var file in files)
                    {
                        var bytes = await File.ReadAllBytesAsync(file, stoppingToken);
                        try
                        {
                            var envelope = JsonSerializer.Deserialize<Envelope>(bytes)
                                ?? throw new InvalidDataException("Invalid telemetry spool record.");
                            records.Add(envelope.ToRecord());
                        }
                        catch (Exception exception) when (exception is JsonException or InvalidDataException)
                        {
                            Quarantine(file, exception);
                        }
                    }
                    if (records.Count > 0) return records.ToArray();
                    continue;
                }
            }
            finally { _gate.Release(); }
            await Task.Delay(200, stoppingToken);
        }
    }

    public async Task AcknowledgeAsync(TelemetryRecord[] records, CancellationToken cancellationToken)
    {
        await _gate.WaitAsync(cancellationToken);
        try
        {
            foreach (var record in records)
            {
                var path = PathFor(record);
                if (File.Exists(path)) File.Delete(path);
                _index.TryRemove(path, out _);
            }
            DurableDirectorySync.Flush(_directory);
        }
        finally { _gate.Release(); }
    }

    private string PathFor(TelemetryRecord record)
    {
        var key = record.ReportId ?? $"{record.DeviceId}:{InstantPattern.ExtendedIso.Format(record.RecordedAt)}";
        return Path.Combine(_directory, Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(key))) + ".json");
    }

    private void Quarantine(string path, Exception reason)
    {
        var quarantinedPath = DurableSpoolQuarantine.Move(_quarantineDirectory, path);
        Interlocked.Add(ref _quarantinedBytes, new FileInfo(quarantinedPath).Length);
        Interlocked.Increment(ref _quarantinedRecords);
        _index.TryRemove(path, out _);
        DurableDirectorySync.Flush(_directory);
        DurableDirectorySync.Flush(_quarantineDirectory);
        _logger?.LogError(reason, "Invalid telemetry spool item {SpoolFile} was preserved in quarantine.",
            Path.GetFileName(quarantinedPath));
    }

    public void Dispose()
    {
        _owner.Dispose();
        _gate.Dispose();
    }

    public sealed record Envelope(int Version, long DeviceId, string RecordedAt, string TerminalTime,
        int SignalStrength, uint PumpRunningTime, double[] Values, string? ReportId = null,
        double? CurrentPeriodAllowedVolumeLiters = null)
    {
        public static Envelope From(TelemetryRecord r) => new(2, r.DeviceId,
            InstantPattern.ExtendedIso.Format(r.RecordedAt), InstantPattern.ExtendedIso.Format(r.TerminalTime),
            r.SignalStrength, r.PumpRunningTime,
            [r.MainVoltage, r.BackupVoltage, r.PositiveCumulative, r.ReverseCumulative,
             r.InstantaneousFlow, r.RemainingAmount, r.RemainingAllowance, r.AdditionalUsage,
             r.MaxDailyTraffic, r.AvgDailyFlowRate], r.ReportId, r.CurrentPeriodAllowedVolumeLiters);

        public TelemetryRecord ToRecord()
        {
            if (Version is not (1 or 2) || Values is not { Length: 10 } ||
                string.IsNullOrWhiteSpace(RecordedAt) || string.IsNullOrWhiteSpace(TerminalTime))
                throw new InvalidDataException("Unsupported telemetry spool format.");
            var recordedAt = InstantPattern.ExtendedIso.Parse(RecordedAt);
            var terminalTime = InstantPattern.ExtendedIso.Parse(TerminalTime);
            if (!recordedAt.Success || !terminalTime.Success)
                throw new InvalidDataException("Invalid telemetry spool timestamp.");
            return new TelemetryRecord
            {
                DeviceId = DeviceId, ReportId = ReportId, RecordedAt = recordedAt.Value,
                TerminalTime = terminalTime.Value,
                SignalStrength = SignalStrength, PumpRunningTime = PumpRunningTime,
                MainVoltage = Values[0], BackupVoltage = Values[1], PositiveCumulative = Values[2],
                ReverseCumulative = Values[3], InstantaneousFlow = Values[4], RemainingAmount = Values[5],
                RemainingAllowance = Values[6], AdditionalUsage = Values[7],
                MaxDailyTraffic = Values[8], AvgDailyFlowRate = Values[9],
                CurrentPeriodAllowedVolumeLiters = Version == 2 ? CurrentPeriodAllowedVolumeLiters : null
            };
        }
    }
}
