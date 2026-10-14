using System.Security.Cryptography;
using System.Diagnostics.Metrics;
using System.Text;
using System.Text.Json;
using WaterMeterServer.Domain.Interfaces;
using WaterMeterServer.Domain.Models;

namespace WaterMeterServer.Infrastructure.Buffering;

public sealed class DurableTelemetryReportBuffer : IDurableTelemetryReportBuffer, IDisposable
{
    private static readonly Meter Metrics = new("WaterMeterServer.TelemetryReportSpool", "1.0.0");
    private static readonly Counter<long> RejectedCounter = Metrics.CreateCounter<long>("telemetry.reports.spool.rejected");
    private readonly string _directory;
    private readonly long _maximumBytes;
    private readonly SemaphoreSlim _gate = new(1, 1);
    private readonly DurableSpoolFileIndex _index;
    private readonly FileStream _owner;

    public DurableTelemetryReportBuffer(string directory, long maximumBytes)
    {
        if (maximumBytes <= 0) throw new ArgumentOutOfRangeException(nameof(maximumBytes));
        _directory = Path.GetFullPath(directory);
        _maximumBytes = maximumBytes;
        Directory.CreateDirectory(_directory);
        _owner = new FileStream(Path.Combine(_directory, ".owner"), FileMode.OpenOrCreate,
            FileAccess.ReadWrite, FileShare.None);
        foreach (var temporary in Directory.EnumerateFiles(_directory, "*.json.tmp"))
            File.Delete(temporary);
        _index = new DurableSpoolFileIndex(Directory.EnumerateFiles(_directory, "*.json"));
        Metrics.CreateObservableGauge("telemetry.reports.spool.records", () => _index.Count);
        Metrics.CreateObservableGauge("telemetry.reports.spool.bytes", () => _index.UsedBytes, "By");
        Metrics.CreateObservableGauge("telemetry.reports.spool.oldest.age", () => _index.OldestAgeSeconds(DateTime.UtcNow), "s");
    }

    public async ValueTask PushReportAsync(
        DurableTelemetryReport report,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(report);
        if (report.DeviceId <= 0) throw new ArgumentOutOfRangeException(nameof(report));
        if (report.ObjectId is not (0xB05C or 0xB070 or 0x70EE))
            throw new ArgumentOutOfRangeException(nameof(report), "Only supported durable report object IDs may be spooled.");
        if (string.IsNullOrWhiteSpace(report.ReportId)) throw new ArgumentException("A stable report ID is required.", nameof(report));
        if (report.Payload.Length == 0) throw new ArgumentException("A report payload is required.", nameof(report));

        var bytes = JsonSerializer.SerializeToUtf8Bytes(Envelope.From(report));
        await _gate.WaitAsync(cancellationToken);
        try
        {
            var path = PathFor(report.ReportId);
            if (File.Exists(path))
            {
                var existing = JsonSerializer.Deserialize<Envelope>(await File.ReadAllBytesAsync(path, cancellationToken));
                if (existing is null || existing.DeviceId != report.DeviceId || existing.ObjectId != report.ObjectId ||
                    !StringComparer.Ordinal.Equals(existing.ReportId, report.ReportId) ||
                    !existing.Payload.AsSpan().SequenceEqual(report.Payload))
                    throw new InvalidDataException("A report ID is already present in the spool with different content.");
                DurableDirectorySync.Flush(_directory);
                if (!_index.Contains(path))
                    _index.Add(path, new FileInfo(path).Length, File.GetCreationTimeUtc(path));
                return;
            }

            if (bytes.LongLength > _maximumBytes - _index.UsedBytes)
            {
                RejectedCounter.Add(1);
                throw new IOException("Telemetry report spool capacity reached; report was not accepted.");
            }

            var temporary = path + ".tmp";
            try
            {
                await using (var stream = new FileStream(temporary, FileMode.Create, FileAccess.Write, FileShare.None,
                    4096, FileOptions.Asynchronous | FileOptions.WriteThrough))
                {
                    await stream.WriteAsync(bytes, cancellationToken);
                    stream.Flush(flushToDisk: true);
                }
                File.Move(temporary, path);
                DurableDirectorySync.Flush(_directory);
                _index.Add(path, bytes.LongLength, File.GetCreationTimeUtc(path));
            }
            finally
            {
                if (File.Exists(temporary)) File.Delete(temporary);
            }
        }
        finally { _gate.Release(); }
    }

    public async Task<DurableTelemetryReport[]> PopReportsAsync(int maxCount, CancellationToken cancellationToken)
    {
        if (maxCount <= 0) throw new ArgumentOutOfRangeException(nameof(maxCount));
        while (true)
        {
            cancellationToken.ThrowIfCancellationRequested();
            await _gate.WaitAsync(cancellationToken);
            try
            {
                var files = _index.GetOldestPaths(maxCount);
                if (files.Length > 0)
                {
                    var reports = new List<DurableTelemetryReport>(files.Length);
                    foreach (var file in files)
                    {
                        var envelope = JsonSerializer.Deserialize<Envelope>(await File.ReadAllBytesAsync(file, cancellationToken))
                            ?? throw new InvalidDataException($"Invalid telemetry report spool file '{Path.GetFileName(file)}'.");
                        reports.Add(envelope.ToReport());
                    }
                    return reports.ToArray();
                }
            }
            finally { _gate.Release(); }
            await Task.Delay(200, cancellationToken);
        }
    }

    public async Task AcknowledgeAsync(DurableTelemetryReport[] reports, CancellationToken cancellationToken)
    {
        await _gate.WaitAsync(cancellationToken);
        try
        {
            foreach (var report in reports)
            {
                var path = PathFor(report.ReportId);
                if (File.Exists(path)) File.Delete(path);
                _index.TryRemove(path, out _);
            }
            DurableDirectorySync.Flush(_directory);
        }
        finally { _gate.Release(); }
    }

    private string PathFor(string reportId) => Path.Combine(_directory,
        Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(reportId))) + ".json");

    public void Dispose()
    {
        _owner.Dispose();
        _gate.Dispose();
    }

    private sealed record Envelope(int Version, long DeviceId, ushort ObjectId, string ReportId,
        byte[] Payload, long ReceivedAtUnixTicks, long? TerminalTimeUnixTicks)
    {
        public static Envelope From(DurableTelemetryReport report) => new(1, report.DeviceId,
            report.ObjectId, report.ReportId, report.Payload, report.ReceivedAt.ToUnixTimeTicks(),
            report.TerminalTime?.ToUnixTimeTicks());

        public DurableTelemetryReport ToReport()
        {
            if (Version != 1 || DeviceId <= 0 || ObjectId == 0 || string.IsNullOrWhiteSpace(ReportId) || Payload.Length == 0)
                throw new InvalidDataException("Unsupported or invalid telemetry report spool record.");
            return new DurableTelemetryReport(DeviceId, ObjectId, ReportId, Payload,
                NodaTime.Instant.FromUnixTimeTicks(ReceivedAtUnixTicks),
                TerminalTimeUnixTicks is long ticks ? NodaTime.Instant.FromUnixTimeTicks(ticks) : null);
        }
    }
}
