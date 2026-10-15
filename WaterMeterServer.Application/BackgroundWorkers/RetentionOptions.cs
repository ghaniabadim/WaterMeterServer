namespace WaterMeterServer.Application.BackgroundWorkers;

public sealed class RetentionOptions
{
    public bool Enabled { get; init; }
    public int IntervalHours { get; init; } = 24;
    public int BatchSize { get; init; } = 1000;
    public int SystemEventLogDays { get; init; }
    public int CommunicationLogDays { get; init; }
    public int TelemetryRecordDays { get; init; }
    public int RawRecordDays { get; init; }
    public int DailyFrozenLogDays { get; init; }
    public int AlarmStatusLogDays { get; init; }

    public void Validate()
    {
        if (IntervalHours <= 0) throw new ArgumentOutOfRangeException(nameof(IntervalHours));
        if (BatchSize <= 0) throw new ArgumentOutOfRangeException(nameof(BatchSize));
        if (SystemEventLogDays < 0 || CommunicationLogDays < 0 || TelemetryRecordDays < 0 ||
            RawRecordDays < 0 || DailyFrozenLogDays < 0 || AlarmStatusLogDays < 0)
            throw new ArgumentOutOfRangeException(nameof(RetentionOptions), "Retention days must be zero (disabled) or positive.");
    }
}
