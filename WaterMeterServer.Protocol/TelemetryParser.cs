using System.Buffers.Binary;
using WaterMeterServer.Domain.Entities;

namespace WaterMeterServer.Protocol
{
    public static class TelemetryParser
    {
        public const int LegacyPayloadLength70F2 = 49;
        public const int PayloadLength70F2 = 50;

        public static bool IsSupportedPayloadLength70F2(int length)
            => length is LegacyPayloadLength70F2 or PayloadLength70F2;

        public static TelemetryRecord Parse70F2(
            ReadOnlySpan<byte> data,
            long deviceId,
            uint? sessionId = null,
            byte? mid = null)
        {
            if (!IsSupportedPayloadLength70F2(data.Length))
                throw new ArgumentException(
                    $"70F2 payload must be {LegacyPayloadLength70F2} or {PayloadLength70F2} bytes; got {data.Length}.", nameof(data));

            var record = new TelemetryRecord
            {
                DeviceId = deviceId,
                ReportId = ReportIdentity.Create(deviceId, 0x70F2, data,
                    sessionId: sessionId, mid: mid),
                RecordedAt = Utils.DateTimeToInstant(DateTime.UtcNow)
            };

            // 1. Terminal clock (6 Bytes - YYMMDDhhmmss BCD)
            record.TerminalTime = Utils.DateTimeToInstant(ParseBcdDateTime(data.Slice(0, 6)));

            // 2. Main voltage (2 Bytes - Unit 0.001V) - Offset 6
            record.MainVoltage = BinaryPrimitives.ReadUInt16BigEndian(data.Slice(6, 2)) / 1000.0;

            // 3. Backup power voltage (2 Bytes - 0.001V) - Offset 8
            record.BackupVoltage = BinaryPrimitives.ReadUInt16BigEndian(data.Slice(8, 2)) / 1000.0;

            // 4. CSQ-GPRS (1 Byte) - Offset 10
            record.SignalStrength = data[10];

            // 5. Positive cumulative amount (5 Bytes - Unit 10L) - Offset 11
            record.PositiveCumulative = Utils.ReadUint40BigEndian(data.Slice(11, 5)) * 10.0 / 1000.0;

            // 6. Reverse cumulative amount (5 Bytes - Unit 10L) - Offset 16
            record.ReverseCumulative = Utils.ReadUint40BigEndian(data.Slice(16, 5)) * 10.0 / 1000.0;

            // 7. Instantaneous flow rate (3 Bytes - Unit 10 L/h) - Offset 21
            // این فیلد Signed (علامت‌دار) است
            record.InstantaneousFlow = Utils.ReadInt24BigEndian(data.Slice(21, 3)) * 10.0 / 1000.0;

            // 8. The 260803 format uses a five-byte current-period allowed volume.
            // The 260416 format has a four-byte remaining amount at the same offset.
            var isCurrentFormat = data.Length == PayloadLength70F2;
            if (isCurrentFormat)
            {
                var currentPeriodAllowedVolumeInTenLiters = Utils.ReadUint40BigEndian(data.Slice(24, 5));
                record.RemainingAmount = currentPeriodAllowedVolumeInTenLiters;
                record.CurrentPeriodAllowedVolumeLiters = currentPeriodAllowedVolumeInTenLiters * 10.0;
            }
            else
            {
                record.RemainingAmount = BinaryPrimitives.ReadUInt32BigEndian(data.Slice(24, 4));
            }

            var fieldOffset = isCurrentFormat ? 29 : 28;

            // 9. Total pump operating time (4 Bytes)
            record.PumpRunningTime = BinaryPrimitives.ReadUInt32BigEndian(data.Slice(fieldOffset, 4));
            fieldOffset += 4;

            // 10. Remaining allowance (5 Bytes - Unit 10L)
            record.RemainingAllowance = Utils.ReadUint40BigEndian(data.Slice(fieldOffset, 5)) * 10.0 / 1000.0;
            fieldOffset += 5;

            // 11. Additional usage (5 Bytes - Unit 10L)
            record.AdditionalUsage = Utils.ReadUint40BigEndian(data.Slice(fieldOffset, 5)) * 10.0 / 1000.0;
            fieldOffset += 5;

            // 12. Maximum daily traffic (3 Bytes - Unit 10L/h)
            record.MaxDailyTraffic = Utils.ReadInt24BigEndian(data.Slice(fieldOffset, 3)) * 10.0 / 1000.0;
            fieldOffset += 3;

            // 13. Average daily flow rate (4 Bytes - Unit L/h; 1600 represents 16.00 L/h)
            record.AvgDailyFlowRate = BinaryPrimitives.ReadUInt32BigEndian(data.Slice(fieldOffset, 4)) / 100.0;

            return record;
        }

        private static DateTime ParseBcdDateTime(ReadOnlySpan<byte> bcd)
        {
            if (bcd.Length != 6)
                throw new ArgumentException("70F2 clock must contain exactly 6 BCD bytes.", nameof(bcd));

            foreach (byte value in bcd)
            {
                if ((value >> 4) > 9 || (value & 0x0F) > 9)
                    throw new ArgumentException("70F2 clock contains an invalid BCD digit.", nameof(bcd));
            }

            return new DateTime(
                2000 + Utils.BcdToByte(bcd[0]),
                Utils.BcdToByte(bcd[1]),
                Utils.BcdToByte(bcd[2]),
                Utils.BcdToByte(bcd[3]),
                Utils.BcdToByte(bcd[4]),
                Utils.BcdToByte(bcd[5]),
                DateTimeKind.Utc);
        }
    }
}
