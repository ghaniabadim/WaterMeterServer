using System.Buffers.Binary;
using WaterMeterServer.Domain.Constants;
using WaterMeterServer.Domain.Entities;
using WaterMeterServer.Domain.Models;
using WaterMeterServer.Protocol;

namespace WaterMeterServer.Protocol.Tests;

public sealed class TelemetryParserTests
{
    [Theory]
    [InlineData(0x04, 1, true)]
    [InlineData(0x04, 3, true)]
    [InlineData(0x04, 4, false)]
    [InlineData(0x07, 2, true)]
    [InlineData(0x08, 3, true)]
    [InlineData(0x05, 1, false)]
    [InlineData(0x05, 3, false)]
    public void CommandRetryPolicy_RetriesOnlySafeReadsWithinAttemptLimit(byte functionCode, int attempts, bool expected)
    {
        Assert.Equal(expected, CommandRetryPolicy.CanRetry(functionCode, attempts));
    }

    [Fact]
    public void CommandRetryPolicy_UsesFourTotalAttemptsAndThirtySecondSpacing()
    {
        Assert.Equal(4, CommandRetryPolicy.MaximumAttempts);
        Assert.Equal(TimeSpan.FromSeconds(30), CommandRetryPolicy.RetryInterval);
        Assert.Equal(TimeSpan.FromMinutes(10), CommandRetryPolicy.QueueLifetime);
    }

    [Fact]
    public void CommandRetryPolicy_DistinguishesQueueExpiryFromResponseTimeout()
    {
        Assert.Equal(DeviceCommandStatus.QueueExpired,
            CommandRetryPolicy.GetExpiredStatus(false, ProtocolConstants.FunCodeReadData, 0));
        Assert.Null(CommandRetryPolicy.GetExpiredStatus(true, ProtocolConstants.FunCodeReadData, 1));
        Assert.Equal(DeviceCommandStatus.Timeout,
            CommandRetryPolicy.GetExpiredStatus(true, ProtocolConstants.FunCodeReadData, CommandRetryPolicy.MaximumAttempts));
        Assert.Equal(DeviceCommandStatus.Timeout,
            CommandRetryPolicy.GetExpiredStatus(true, ProtocolConstants.FunCodeWriteData, 1));
    }

    [Theory]
    [InlineData(0x04, 0x84, true)]
    [InlineData(0x05, 0x85, true)]
    [InlineData(0x07, 0x87, true)]
    [InlineData(0x07, 0xC7, true)]
    [InlineData(0x08, 0x88, true)]
    [InlineData(0x08, 0xC8, true)]
    [InlineData(0x04, 0x85, false)]
    [InlineData(0x05, 0x84, false)]
    [InlineData(0x07, 0x88, false)]
    [InlineData(0x08, 0xC7, false)]
    public void ResponseFunctionCodeRules_ValidatesMappedCommandResponse(byte request, byte response, bool expected)
    {
        Assert.Equal(expected, ResponseFunctionCodeRules.IsExpectedResponse(request, response));
    }

    [Fact]
    public void Parse70F2_UsesFiftyByteFieldMap()
    {
        var payload = new byte[TelemetryParser.PayloadLength70F2];
        byte[] clock = [0x24, 0x01, 0x02, 0x03, 0x04, 0x05];
        clock.CopyTo(payload, 0);
        BinaryPrimitives.WriteUInt16BigEndian(payload.AsSpan(6, 2), 2500);
        BinaryPrimitives.WriteUInt16BigEndian(payload.AsSpan(8, 2), 3300);
        payload[10] = 17;
        new byte[] { 0x00, 0x00, 0x00, 0x00, 0x64 }.CopyTo(payload, 11);
        new byte[] { 0x00, 0x00, 0x00, 0x00, 0x32 }.CopyTo(payload, 16);
        new byte[] { 0xFF, 0xFF, 0xFE }.CopyTo(payload, 21);
        new byte[] { 0x01, 0x02, 0x03, 0x04, 0x05 }.CopyTo(payload, 24);
        BinaryPrimitives.WriteUInt32BigEndian(payload.AsSpan(29, 4), 0x01020304);
        new byte[] { 0x00, 0x00, 0x00, 0x00, 0x0A }.CopyTo(payload, 33);
        new byte[] { 0x00, 0x00, 0x00, 0x00, 0x14 }.CopyTo(payload, 38);
        new byte[] { 0xFF, 0xFF, 0xFD }.CopyTo(payload, 43);
        BinaryPrimitives.WriteUInt32BigEndian(payload.AsSpan(46, 4), 1600);

        var result = TelemetryParser.Parse70F2(payload, deviceId: 123);

        Assert.Equal(123, result.DeviceId);
        Assert.Equal(new DateTime(2024, 1, 2, 3, 4, 5, DateTimeKind.Utc), result.TerminalTime.ToDateTimeUtc());
        Assert.Equal(2.5, result.MainVoltage, 6);
        Assert.Equal(3.3, result.BackupVoltage, 6);
        Assert.Equal(17, result.SignalStrength);
        Assert.Equal(1.0, result.PositiveCumulative, 6);
        Assert.Equal(0.5, result.ReverseCumulative, 6);
        Assert.Equal(-0.02, result.InstantaneousFlow, 6);
        Assert.Equal((double)0x0102030405L, result.RemainingAmount);
        Assert.Equal((double)0x0102030405L * 10.0, result.CurrentPeriodAllowedVolumeLiters);
        Assert.Equal(0x01020304u, result.PumpRunningTime);
        Assert.Equal(0.1, result.RemainingAllowance, 6);
        Assert.Equal(0.2, result.AdditionalUsage, 6);
        Assert.Equal(-0.03, result.MaxDailyTraffic, 6);
        Assert.Equal(16.0, result.AvgDailyFlowRate, 6);
    }

    [Fact]
    public void Parse70F2_UsesLegacyFortyNineByteFieldMap()
    {
        var payload = new byte[TelemetryParser.LegacyPayloadLength70F2];
        byte[] clock = [0x24, 0x01, 0x02, 0x03, 0x04, 0x05];
        clock.CopyTo(payload, 0);
        BinaryPrimitives.WriteUInt16BigEndian(payload.AsSpan(6, 2), 2500);
        BinaryPrimitives.WriteUInt16BigEndian(payload.AsSpan(8, 2), 3300);
        payload[10] = 17;
        new byte[] { 0x00, 0x00, 0x00, 0x00, 0x64 }.CopyTo(payload, 11);
        new byte[] { 0x00, 0x00, 0x00, 0x00, 0x32 }.CopyTo(payload, 16);
        new byte[] { 0xFF, 0xFF, 0xFE }.CopyTo(payload, 21);
        BinaryPrimitives.WriteUInt32BigEndian(payload.AsSpan(24, 4), 0x01020304);
        BinaryPrimitives.WriteUInt32BigEndian(payload.AsSpan(28, 4), 0x01020304);
        new byte[] { 0x00, 0x00, 0x00, 0x00, 0x0A }.CopyTo(payload, 32);
        new byte[] { 0x00, 0x00, 0x00, 0x00, 0x14 }.CopyTo(payload, 37);
        new byte[] { 0xFF, 0xFF, 0xFD }.CopyTo(payload, 42);
        BinaryPrimitives.WriteUInt32BigEndian(payload.AsSpan(45, 4), 1600);

        var result = TelemetryParser.Parse70F2(payload, deviceId: 123);

        Assert.Equal((double)0x01020304u, result.RemainingAmount);
        Assert.Null(result.CurrentPeriodAllowedVolumeLiters);
        Assert.Equal(0x01020304u, result.PumpRunningTime);
        Assert.Equal(0.1, result.RemainingAllowance, 6);
        Assert.Equal(0.2, result.AdditionalUsage, 6);
        Assert.Equal(-0.03, result.MaxDailyTraffic, 6);
        Assert.Equal(16.0, result.AvgDailyFlowRate, 6);
    }

    [Fact]
    public void Parse70F2_ReportIdUsesSessionAndMidAsFrameIdentity()
    {
        var payload = new byte[TelemetryParser.PayloadLength70F2];
        new byte[] { 0x24, 0x01, 0x02, 0x03, 0x04, 0x05 }.CopyTo(payload, 0);
        var first = TelemetryParser.Parse70F2(payload, 42, sessionId: 101, mid: 7);
        Thread.Sleep(2);
        var replay = TelemetryParser.Parse70F2(payload, 42, sessionId: 101, mid: 7);
        var nextMid = TelemetryParser.Parse70F2(payload, 42, sessionId: 101, mid: 8);
        var reconnect = TelemetryParser.Parse70F2(payload, 42, sessionId: 202, mid: 7);
        var otherDevice = TelemetryParser.Parse70F2(payload, 43, sessionId: 101, mid: 7);

        Assert.NotEqual(first.RecordedAt, replay.RecordedAt);
        Assert.Equal(first.ReportId, replay.ReportId);
        Assert.NotEqual(first.ReportId, nextMid.ReportId);
        Assert.NotEqual(first.ReportId, reconnect.ReportId);
        Assert.NotEqual(first.ReportId, otherDevice.ReportId);
    }

    [Theory]
    [InlineData(48)]
    [InlineData(51)]
    public void Parse70F2_RejectsPayloadWithWrongLength(int length)
    {
        Assert.Throws<ArgumentException>(() =>
            TelemetryParser.Parse70F2(new byte[length], deviceId: 123));
    }

    [Fact]
    public void Parse70F2_RejectsInvalidBcdClock()
    {
        var payload = new byte[TelemetryParser.PayloadLength70F2];
        payload[0] = 0x2A;

        Assert.Throws<ArgumentException>(() =>
            TelemetryParser.Parse70F2(payload, deviceId: 123));
    }

    [Fact]
    public void ParseB06B_UsesTwentyFiveByteRecordLayout()
    {
        byte[] payload =
        [
            0x24, 0x01, 0x02, 0x03, 0x04,
            0x00, 0x01, 0x02, 0x03, 0x04, 0x05, 0x06, 0x07,
            0x08, 0x09, 0x0A, 0x0B, 0x0C, 0x0D, 0x0E, 0x0F,
            0xFF, 0xFF, 0xFD, 0xA5
        ];

        var result = RecordPayloadParser.ParseB06B(payload);

        Assert.Equal(new DateTime(2024, 1, 2, 3, 4, 0, DateTimeKind.Utc), result.TimestampUtc);
        Assert.Equal(0x0001020304050607ul, result.PositiveCumulative);
        Assert.Equal(0x08090A0B0C0D0E0Ful, result.ReverseCumulative);
        Assert.Equal(-3, result.InstantaneousFlow);
        Assert.Equal(0xA5, result.Reserved);
    }

    [Theory]
    [InlineData(0xB033)]
    [InlineData(0xB034)]
    public void ParseDailyPeriodRecord_UsesBcdYearMonthAndThirtyOneUnsignedLiterValues(int objectId)
    {
        var payload = new byte[RecordPayloadParser.DailyCumulativePayloadLength];
        payload[0] = 0x24;
        payload[1] = 0x02;
        for (int index = 0; index < 31; index++)
            BinaryPrimitives.WriteUInt64BigEndian(payload.AsSpan(2 + index * 8, 8), (ulong)(1000 + index));

        var result = objectId == 0xB033
            ? RecordPayloadParser.ParseB033(payload)
            : RecordPayloadParser.ParseB034(payload);

        Assert.Equal(2024, result.Year);
        Assert.Equal(2, result.Month);
        Assert.Equal(31, result.ValuesInLiters.Count);
        Assert.Equal(1000ul, result.ValuesInLiters[0]);
        Assert.Equal(1030ul, result.ValuesInLiters[30]);
    }

    [Theory]
    [InlineData(0xB035)]
    [InlineData(0xB036)]
    public void ParseMonthlyPeriodRecord_UsesBcdYearAndTwelveUnsignedLiterValues(int objectId)
    {
        var payload = new byte[RecordPayloadParser.MonthlyCumulativePayloadLength];
        payload[0] = 0x25;
        for (int index = 0; index < 12; index++)
            BinaryPrimitives.WriteUInt64BigEndian(payload.AsSpan(1 + index * 8, 8), (ulong)(2000 + index));

        var result = objectId == 0xB035
            ? RecordPayloadParser.ParseB035(payload)
            : RecordPayloadParser.ParseB036(payload);

        Assert.Equal(2025, result.Year);
        Assert.Null(result.Month);
        Assert.Equal(12, result.ValuesInLiters.Count);
        Assert.Equal(2000ul, result.ValuesInLiters[0]);
        Assert.Equal(2011ul, result.ValuesInLiters[11]);
    }

    [Theory]
    [InlineData(0x2A, 0x01)]
    [InlineData(0x24, 0x1A)]
    [InlineData(0x24, 0x13)]
    public void ParseDailyPeriodRecord_RejectsInvalidBcdAndMonthRange(byte year, byte month)
    {
        var payload = new byte[RecordPayloadParser.DailyCumulativePayloadLength];
        payload[0] = year;
        payload[1] = month;

        Assert.Throws<ArgumentException>(() => RecordPayloadParser.ParseB033(payload));
    }

    [Fact]
    public void ParseMonthlyPeriodRecord_RejectsInvalidBcdYear()
    {
        var payload = new byte[RecordPayloadParser.MonthlyCumulativePayloadLength];
        payload[0] = 0x2A;

        Assert.Throws<ArgumentException>(() => RecordPayloadParser.ParseB035(payload));
    }

    [Fact]
    public void Parse70EE_ParsesAllTenEventRecordsIndependently()
    {
        var payload = new byte[TerminalEventParser.PayloadLength];
        for (int index = 0; index < TerminalEventParser.EventCount; index++)
        {
            var item = payload.AsSpan(index * TerminalEventParser.EventRecordLength, TerminalEventParser.EventRecordLength);
            new byte[] { 0x24, 0x01, 0x02, 0x03, 0x04, (byte)(0x10 + index) }.CopyTo(item);
            BinaryPrimitives.WriteUInt16BigEndian(item.Slice(6, 2), (ushort)(0x1000 + index));
            item[8] = (byte)index;
        }

        var records = TerminalEventParser.Parse70EE(payload);

        Assert.Equal(10, records.Count);
        Assert.Equal(new DateTime(2024, 1, 2, 3, 4, 10, DateTimeKind.Utc), records[0].TimestampUtc);
        Assert.Equal((ushort)0x1009, records[9].EventCode);
        Assert.Equal((byte)9, records[9].SubEventCode);
    }

    [Theory]
    [InlineData(89)]
    [InlineData(91)]
    public void Parse70EE_RejectsPayloadWithWrongLength(int length)
    {
        Assert.Throws<ArgumentException>(() => TerminalEventParser.Parse70EE(new byte[length]));
    }

    [Theory]
    [InlineData(0x6A)]
    [InlineData(0x99)]
    public void Parse70EE_RejectsInvalidBcdTimestampInsteadOfUsingCurrentTime(byte seconds)
    {
        var payload = new byte[TerminalEventParser.PayloadLength];
        payload[5] = seconds;

        Assert.Throws<ArgumentException>(() => TerminalEventParser.Parse70EE(payload));
    }

    [Fact]
    public void ParseB05C_ParsesTwoFortyBitCumulativeValues()
    {
        byte[] payload = [0x01, 0x02, 0x03, 0x04, 0x05, 0xA1, 0xA2, 0xA3, 0xA4, 0xA5];

        var result = DailyFrozenPayloadParser.ParseB05C(payload);

        Assert.Equal(0x0102030405L, result.PositiveCumulativeRaw);
        Assert.Equal(0xA1A2A3A4A5L, result.ReverseCumulativeRaw);
    }

    [Theory]
    [InlineData(9)]
    [InlineData(11)]
    public void ParseB05C_RejectsPayloadWithWrongLength(int length)
    {
        Assert.Throws<ArgumentException>(() => DailyFrozenPayloadParser.ParseB05C(new byte[length]));
    }

    [Fact]
    public void ParseB070_MapsStatusBitsAcrossAllThreeBytes()
    {
        var result = AlarmStatusPayloadParser.ParseB070([0x0F, 0x7B, 0x9B]);

        Assert.True(result.PumpOff);
        Assert.True(result.MeterRemoved);
        Assert.True(result.MagneticInterference);
        Assert.True(result.RelayFault);
        Assert.True(result.EmptyPipe);
        Assert.True(result.ExcitationAlarm);
        Assert.True(result.LowSignal);
        Assert.True(result.MeasurementError);
        Assert.True(result.Backflow);
        Assert.True(result.AbnormallyHighFlow);
        Assert.True(result.StorageError);
        Assert.True(result.TrafficCollectionError);
        Assert.True(result.LowBattery);
        Assert.True(result.PowerLockout);
        Assert.True(result.ExternalPowerConnected);
    }

    [Theory]
    [InlineData(2)]
    [InlineData(4)]
    public void ParseB070_RejectsPayloadWithWrongLength(int length)
    {
        Assert.Throws<ArgumentException>(() => AlarmStatusPayloadParser.ParseB070(new byte[length]));
    }

    [Theory]
    [InlineData(24)]
    [InlineData(26)]
    public void ParseB06B_RejectsPayloadWithWrongLength(int length)
    {
        Assert.Throws<ArgumentException>(() =>
            RecordPayloadParser.ParseB06B(new byte[length]));
    }

    [Fact]
    public void ParseB06B_RejectsInvalidBcdTimestamp()
    {
        byte[] payload = new byte[RecordPayloadParser.B06BPayloadLength];
        payload[1] = 0x1A;

        Assert.Throws<ArgumentException>(() => RecordPayloadParser.ParseB06B(payload));
    }

    [Fact]
    public void ParseRecordResponse_UsesObjectIdAtElevenAndCountAtThirteen()
    {
        byte[] data = new byte[RecordResponseParser.RecordsOffset + RecordPayloadParser.B06BPayloadLength];
        data[8] = 0x87;
        data[9] = 0x12;
        data[10] = 0x34;
        data[11] = 0xB0;
        data[12] = 0x6B;
        data[13] = 1;
        new byte[]
        {
            0x24, 0x01, 0x02, 0x03, 0x04,
            0, 0, 0, 0, 0, 0, 0, 1,
            0, 0, 0, 0, 0, 0, 0, 2,
            0, 0, 1, 0xA5
        }.CopyTo(data, RecordResponseParser.RecordsOffset);

        var result = RecordResponseParser.Parse(data);

        Assert.Equal(0xB06B, result.RecordObjectId);
        Assert.Equal((byte)1, result.RecordCount);
        Assert.False(result.IsRejected);
        Assert.Single(result.Records);
        Assert.Equal(25, result.Records[0].Length);
        Assert.Equal(new DateTime(2024, 1, 2, 3, 4, 0, DateTimeKind.Utc),
            RecordPayloadParser.ParseB06B(result.Records[0]).TimestampUtc);
    }

    [Theory]
    [InlineData(0xB033, 250)]
    [InlineData(0xB034, 250)]
    [InlineData(0xB035, 97)]
    [InlineData(0xB036, 97)]
    public void ParseRecordResponse_UsesDocumentedLengthForPeriodRecordObjects(
        int objectId,
        int recordLength)
    {
        byte[] data = new byte[RecordResponseParser.RecordsOffset + recordLength];
        BinaryPrimitives.WriteUInt16BigEndian(data.AsSpan(11, 2), (ushort)objectId);
        data[13] = 1;
        var rawRecord = data.AsSpan(RecordResponseParser.RecordsOffset);
        rawRecord.Fill(0xA5);
        rawRecord[0] = 0x24;
        if (objectId is 0xB033 or 0xB034)
            rawRecord[1] = 0x02;

        var result = RecordResponseParser.Parse(data);

        Assert.Equal((ushort)objectId, result.RecordObjectId);
        Assert.Equal((byte)1, result.RecordCount);
        Assert.False(result.IsRejected);
        var record = Assert.Single(result.Records);
        Assert.Equal(recordLength, record.Length);
        Assert.Equal((byte)0x24, record[0]);
        Assert.All(record.Skip(objectId is 0xB033 or 0xB034 ? 2 : 1),
            value => Assert.Equal((byte)0xA5, value));
    }

    [Theory]
    [InlineData(0xB033, 250)]
    [InlineData(0xB034, 250)]
    [InlineData(0xB035, 97)]
    [InlineData(0xB036, 97)]
    public void ParseRecordResponse_RejectsTruncatedPeriodRecordObjects(int objectId, int recordLength)
    {
        byte[] data = new byte[RecordResponseParser.RecordsOffset + recordLength - 1];
        BinaryPrimitives.WriteUInt16BigEndian(data.AsSpan(11, 2), (ushort)objectId);
        data[13] = 1;

        Assert.Throws<ArgumentException>(() => RecordResponseParser.Parse(data));
    }

    [Fact]
    public void ParseRecordResponse_RecognizesRejectedCountMarkerAtOffsetThirteen()
    {
        byte[] data = new byte[RecordResponseParser.RecordsOffset];
        data[11] = 0xB0;
        data[12] = 0x6B;
        data[13] = 0xFF;

        var result = RecordResponseParser.Parse(data);

        Assert.True(result.IsRejected);
        Assert.Empty(result.Records);
    }

    [Fact]
    public void ParseRecordResponse_RejectsTruncatedRecordPayload()
    {
        byte[] data = new byte[RecordResponseParser.RecordsOffset + 24];
        data[11] = 0xB0;
        data[12] = 0x6B;
        data[13] = 1;

        Assert.Throws<ArgumentException>(() => RecordResponseParser.Parse(data));
    }
}
