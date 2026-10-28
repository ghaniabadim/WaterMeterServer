using WaterMeterServer.Domain.Interfaces;

namespace WaterMeterServer.Protocol;

/// <summary>
/// Protocol-specific frame parsing and response construction selected for a TCP listener.
/// </summary>
public interface IMeterProtocolAdapter
{
    string ProtocolProfileCode { get; }
    IProtocolFrameParser FrameParser { get; }
    IProtocolBuilder FrameBuilder { get; }
}

public interface IMeterProtocolAdapterRegistry
{
    IMeterProtocolAdapter GetRequired(string protocolProfileCode);
}

public sealed class MeterProtocolAdapterRegistry : IMeterProtocolAdapterRegistry
{
    private readonly IReadOnlyDictionary<string, IMeterProtocolAdapter> _adapters;

    public MeterProtocolAdapterRegistry(IEnumerable<IMeterProtocolAdapter> adapters)
    {
        ArgumentNullException.ThrowIfNull(adapters);
        var registered = new Dictionary<string, IMeterProtocolAdapter>(StringComparer.Ordinal);
        foreach (var adapter in adapters)
        {
            ArgumentNullException.ThrowIfNull(adapter);
            if (string.IsNullOrWhiteSpace(adapter.ProtocolProfileCode))
                throw new ArgumentException("A protocol adapter must declare its profile code.", nameof(adapters));
            if (!registered.TryAdd(adapter.ProtocolProfileCode, adapter))
                throw new ArgumentException(
                    $"More than one adapter is registered for protocol profile '{adapter.ProtocolProfileCode}'.",
                    nameof(adapters));
        }

        _adapters = registered;
    }

    public IMeterProtocolAdapter GetRequired(string protocolProfileCode)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(protocolProfileCode);
        if (_adapters.TryGetValue(protocolProfileCode, out var adapter))
            return adapter;

        throw new InvalidOperationException(
            $"No meter protocol adapter is registered for profile '{protocolProfileCode}'.");
    }
}

/// <summary>
/// Adapter for the currently implemented Iranian electromagnetic V0.3 protocol.
/// The existing parser and builder remain the implementation, preserving their wire behavior.
/// </summary>
public sealed class IranianElectromagneticV03Adapter : IMeterProtocolAdapter
{
    public const string ProfileCode = "iranian-electromagnetic-v0.3";

    public IranianElectromagneticV03Adapter(FrameParser frameParser, ProtocolBuilder frameBuilder)
    {
        FrameParser = frameParser ?? throw new ArgumentNullException(nameof(frameParser));
        FrameBuilder = frameBuilder ?? throw new ArgumentNullException(nameof(frameBuilder));
    }

    public string ProtocolProfileCode => ProfileCode;
    public IProtocolFrameParser FrameParser { get; }
    public IProtocolBuilder FrameBuilder { get; }
}
