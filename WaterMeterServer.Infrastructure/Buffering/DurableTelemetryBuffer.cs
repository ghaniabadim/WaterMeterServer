using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using NodaTime;
using NodaTime.Text;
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
    private readonly SemaphoreSlim _gate = new(1, 1);
    private readonly Dictionary<string, long> _fileLengths = new(StringComparer.Ordinal);
    private readonly FileStream _owner;
    private long _usedBytes;

    public DurableTelemetryBuffer(string directory, long maximumBytes = 268435456)
    {
        if (maximumBytes <= 0) throw new ArgumentOutOfRangeException(nameof(maximumBytes));
        _directory = Path.GetFullPath(directory);
        _maximumBytes = maximumBytes;
        Directory.CreateDirectory(_directory);
        _owner = new FileStream(Path.Combine(_directory, ".owner"), FileMode.OpenOrCreate,
            FileAccess.ReadWrite, FileShare.None);
        Metrics.CreateObservableGauge("telemetry.spool.records", () => Directory.EnumerateFiles(_directory, "*.json").LongCount());
        Metrics.CreateObservableGauge("telemetry.spool.bytes", () => Directory.EnumerateFiles(_directory, "*.json").Sum(file => new FileInfo(file).Length), "By");
        Metrics.CreateObservableGauge("telemetry.spool.oldest.age", () =>
        {
            var oldest = Directory.EnumerateFiles(_directory, "*.json").Select(File.GetCreationTimeUtc).DefaultIfEmpty(DateTime.UtcNow).Min();
            return Math.Max(0, (DateTime.UtcNow - oldest).TotalSeconds);
        }, "s");
        // A temporary file is never acknowledged as accepted. It can only be left by a
        // process crash before the atomic rename, so it is safe to remove at startup.
        foreach (var temporary in Directory.EnumerateFiles(_directory, "*.json.tmp"))
            File.Delete(temporary);
        foreach (var file in Directory.EnumerateFiles(_directory, "*.json"))
        {
            var length = new FileInfo(file).Length;
            _fileLengths[file] = length;
            _usedBytes += length;
        }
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
                if (!_fileLengths.ContainsKey(path))
                {
                    var existingLength = new FileInfo(path).Length;
                    _fileLengths[path] = existingLength;
                    _usedBytes += existingLength;
                }
                return;
            }
            if (bytes.Length > _maximumBytes - _usedBytes)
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
                _fileLengths[path] = bytes.Length;
                _usedBytes += bytes.Length;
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
            var files = Directory.EnumerateFiles(_directory, "*.json").OrderBy(File.GetCreationTimeUtc).Take(maxCount).ToArray();
                if (files.Length > 0)
                {
                    var records = new List<TelemetryRecord>();
                    foreach (var file in files)
                    {
                        var bytes = await File.ReadAllBytesAsync(file, stoppingToken);
                        var envelope = JsonSerializer.Deserialize<Envelope>(bytes)
                            ?? throw new InvalidDataException("Invalid telemetry spool record.");
                        records.Add(envelope.ToRecord());
                    }
                    return records.ToArray();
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
                if (!File.Exists(path)) continue;
                var length = _fileLengths.TryGetValue(path, out var knownLength)
                    ? knownLength
                    : new FileInfo(path).Length;
                File.Delete(path);
                if (_fileLengths.Remove(path)) _usedBytes -= length;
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

    public void Dispose()
    {
        _owner.Dispose();
        _gate.Dispose();
    }

    public sealed record Envelope(int Version, long DeviceId, string RecordedAt, string TerminalTime,
        int SignalStrength, uint PumpRunningTime, double[] Values, string? ReportId = null)
    {
        public static Envelope From(TelemetryRecord r) => new(1, r.DeviceId,
            InstantPattern.ExtendedIso.Format(r.RecordedAt), InstantPattern.ExtendedIso.Format(r.TerminalTime),
            r.SignalStrength, r.PumpRunningTime,
            [r.MainVoltage, r.BackupVoltage, r.PositiveCumulative, r.ReverseCumulative,
             r.InstantaneousFlow, r.RemainingAmount, r.RemainingAllowance, r.AdditionalUsage,
             r.MaxDailyTraffic, r.AvgDailyFlowRate], r.ReportId);

        public TelemetryRecord ToRecord()
        {
            if (Version != 1 || Values is not { Length: 10 })
                throw new InvalidDataException("Unsupported telemetry spool format.");
            return new TelemetryRecord
            {
                DeviceId = DeviceId, ReportId = ReportId, RecordedAt = InstantPattern.ExtendedIso.Parse(RecordedAt).Value,
                TerminalTime = InstantPattern.ExtendedIso.Parse(TerminalTime).Value,
                SignalStrength = SignalStrength, PumpRunningTime = PumpRunningTime,
                MainVoltage = Values[0], BackupVoltage = Values[1], PositiveCumulative = Values[2],
                ReverseCumulative = Values[3], InstantaneousFlow = Values[4], RemainingAmount = Values[5],
                RemainingAllowance = Values[6], AdditionalUsage = Values[7],
                MaxDailyTraffic = Values[8], AvgDailyFlowRate = Values[9]
            };
        }
    }
}
