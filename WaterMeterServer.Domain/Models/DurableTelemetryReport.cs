using NodaTime;

namespace WaterMeterServer.Domain.Models;

public sealed record DurableTelemetryReport(
    long DeviceId,
    ushort ObjectId,
    string ReportId,
    byte[] Payload,
    Instant ReceivedAt,
    Instant? TerminalTime);
