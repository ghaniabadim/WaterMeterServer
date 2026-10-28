using System.Buffers;

namespace WaterMeterServer.Protocol;

public interface IProtocolFrameParser
{
    int MaximumFrameLength { get; }

    bool TryParse(ref ReadOnlySequence<byte> buffer, out MeterFrame? frame, out byte[]? data);

    bool TryParse(
        ref ReadOnlySequence<byte> buffer,
        out MeterFrame? frame,
        out byte[]? data,
        out string? failureReason);
}
