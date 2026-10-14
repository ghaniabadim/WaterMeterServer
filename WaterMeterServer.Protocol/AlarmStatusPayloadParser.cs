namespace WaterMeterServer.Protocol;

public readonly record struct AlarmStatusPayload(
    bool PumpOff,
    bool MeterRemoved,
    bool MagneticInterference,
    bool RelayFault,
    bool EmptyPipe,
    bool ExcitationAlarm,
    bool LowSignal,
    bool MeasurementError,
    bool Backflow,
    bool AbnormallyHighFlow,
    bool StorageError,
    bool TrafficCollectionError,
    bool LowBattery,
    bool PowerLockout,
    bool ExternalPowerConnected);

public static class AlarmStatusPayloadParser
{
    public const int PayloadLength = 3;

    public static AlarmStatusPayload ParseB070(ReadOnlySpan<byte> payload)
    {
        if (payload.Length != PayloadLength)
            throw new ArgumentException($"B070 payload must be exactly {PayloadLength} bytes.", nameof(payload));

        byte physical = payload[0];
        byte hydraulic = payload[1];
        byte system = payload[2];
        return new AlarmStatusPayload(
            PumpOff: (physical & 0x01) != 0,
            MeterRemoved: (physical & 0x02) != 0,
            MagneticInterference: (physical & 0x04) != 0,
            RelayFault: (physical & 0x08) != 0,
            EmptyPipe: (hydraulic & 0x01) != 0,
            ExcitationAlarm: (hydraulic & 0x02) != 0,
            LowSignal: (hydraulic & 0x08) != 0,
            MeasurementError: (hydraulic & 0x10) != 0,
            Backflow: (hydraulic & 0x20) != 0,
            AbnormallyHighFlow: (hydraulic & 0x40) != 0,
            StorageError: (system & 0x01) != 0,
            TrafficCollectionError: (system & 0x02) != 0,
            LowBattery: (system & 0x08) != 0,
            PowerLockout: (system & 0x10) != 0,
            ExternalPowerConnected: (system & 0x80) != 0);
    }
}
