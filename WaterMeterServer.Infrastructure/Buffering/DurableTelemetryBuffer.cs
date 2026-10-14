using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using NodaTime;
using NodaTime.Text;
using WaterMeterServer.Domain.Entities;
using WaterMeterServer.Domain.Interfaces;

namespace WaterMeterServer.Infrastructure.Buffering;

// Single consumer. Reading leases records; acknowledgement follows the database commit.
public sealed class DurableTelemetryBuffer : ITelemetryBuffer, IDisposable
{
    private readonly string _directory;
    private readonly long _maximumBytes;
    private readonly SemaphoreSlim _gate = new(1, 1);
    private readonly FileStream _owner;

    public DurableTelemetryBuffer(string directory, long maximumBytes = 268435456)
    {
        if (maximumBytes <= 0) throw new ArgumentOutOfRangeException(nameof(maximumBytes));
        _directory = Path.GetFullPath(directory);
        _maximumBytes = maximumBytes;
        Directory.CreateDirectory(_directory);
        _owner = new FileStream(Path.Combine(_directory, ".owner"), FileMode.OpenOrCreate,
            FileAccess.ReadWrite, FileShare.None);
        // A temporary file is never acknowledged as accepted. It can only be left by a
        // process crash before the atomic rename, so it is safe to remove at startup.
        foreach (var temporary in Directory.EnumerateFiles(_directory, "*.json.tmp"))
            File.Delete(temporary);
    }

    public async ValueTask PushRecordAsync(TelemetryRecord record)
    {
        var bytes = JsonSerializer.SerializeToUtf8Bytes(Envelope.From(record));
        await _gate.WaitAsync();
        try
        {
            var path = PathFor(record);
            if (File.Exists(path)) return;
            var used = Directory.EnumerateFiles(_directory, "*.json")
                .Sum(file => new FileInfo(file).Length);
            if (bytes.Length > _maximumBytes - used)
                throw new IOException("Telemetry spool capacity reached; record was not accepted.");
            var temporary = path + ".tmp";
            try
            {
                using (var stream = new FileStream(temporary, FileMode.Create, FileAccess.Write, FileShare.None))
                {
                    await stream.WriteAsync(bytes);
                    stream.Flush(flushToDisk: true);
                }
                File.Move(temporary, path);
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
                var files = Directory.EnumerateFiles(_directory, "*.json").Take(maxCount).ToArray();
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
            foreach (var record in records) File.Delete(PathFor(record));
        }
        finally { _gate.Release(); }
    }

    private string PathFor(TelemetryRecord record)
    {
        var key = $"{record.DeviceId}:{InstantPattern.ExtendedIso.Format(record.RecordedAt)}";
        return Path.Combine(_directory, Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(key))) + ".json");
    }

    public void Dispose()
    {
        _owner.Dispose();
        _gate.Dispose();
    }

    public sealed record Envelope(int Version, long DeviceId, string RecordedAt, string TerminalTime,
        int SignalStrength, uint PumpRunningTime, double[] Values)
    {
        public static Envelope From(TelemetryRecord r) => new(1, r.DeviceId,
            InstantPattern.ExtendedIso.Format(r.RecordedAt), InstantPattern.ExtendedIso.Format(r.TerminalTime),
            r.SignalStrength, r.PumpRunningTime,
            [r.MainVoltage, r.BackupVoltage, r.PositiveCumulative, r.ReverseCumulative,
             r.InstantaneousFlow, r.RemainingAmount, r.RemainingAllowance, r.AdditionalUsage,
             r.MaxDailyTraffic, r.AvgDailyFlowRate]);

        public TelemetryRecord ToRecord()
        {
            if (Version != 1 || Values is not { Length: 10 })
                throw new InvalidDataException("Unsupported telemetry spool format.");
            return new TelemetryRecord
            {
                DeviceId = DeviceId, RecordedAt = InstantPattern.ExtendedIso.Parse(RecordedAt).Value,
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
