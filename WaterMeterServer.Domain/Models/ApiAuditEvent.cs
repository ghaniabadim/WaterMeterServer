using WaterMeterServer.Domain.Entities;

namespace WaterMeterServer.Domain.Models;

public sealed record ApiAuditEvent(long Id, LogLevel Level, string Message, DateTime Timestamp);
