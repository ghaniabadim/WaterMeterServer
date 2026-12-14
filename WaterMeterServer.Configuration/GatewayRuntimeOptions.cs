using Microsoft.Extensions.Configuration;

namespace WaterMeterServer.Configuration;

/// <summary>Validated settings for the TCP gateway and its selected protocol profile.</summary>
public sealed class GatewayRuntimeOptions
{
    public string AesKey { get; }
    public int TcpPort { get; }
    public int MaxConnections { get; }
    public int IdleTimeoutSeconds { get; }
    public int ReadBufferBytes { get; }
    public int MaxBufferedBytes { get; }
    public int MaxFrameLengthBytes { get; }
    public string ProfileCode { get; }

    private GatewayRuntimeOptions(
        string aesKey,
        int tcpPort,
        int maxConnections,
        int idleTimeoutSeconds,
        int readBufferBytes,
        int maxBufferedBytes,
        int maxFrameLengthBytes,
        string profileCode)
    {
        AesKey = aesKey;
        TcpPort = tcpPort;
        MaxConnections = maxConnections;
        IdleTimeoutSeconds = idleTimeoutSeconds;
        ReadBufferBytes = readBufferBytes;
        MaxBufferedBytes = maxBufferedBytes;
        MaxFrameLengthBytes = maxFrameLengthBytes;
        ProfileCode = profileCode;
    }

    public static GatewayRuntimeOptions Read(IConfiguration configuration, string defaultProfileCode)
    {
        var aesKey = configuration["Protocol:AesKey"];
        if (string.IsNullOrWhiteSpace(aesKey))
            throw new InvalidOperationException(
                "Protocol__AesKey must be configured through a secure deployment secret.");

        var tcpPort = configuration.GetValue<int?>("TcpServer:Port") ?? 502;
        if (tcpPort is < 1 or > 65535)
            throw new InvalidOperationException("TcpServer:Port must be between 1 and 65535.");

        var maxConnections = configuration.GetValue<int?>("TcpServer:MaxConnections") ?? 1000;
        if (maxConnections <= 0)
            throw new InvalidOperationException("TcpServer:MaxConnections must be greater than zero.");

        var idleTimeoutSeconds = configuration.GetValue<int?>("TcpServer:IdleTimeoutSeconds") ?? 300;
        if (idleTimeoutSeconds <= 0)
            throw new InvalidOperationException("TcpServer:IdleTimeoutSeconds must be greater than zero.");

        var readBufferBytes = configuration.GetValue<int?>("TcpServer:ReadBufferBytes") ?? 4096;
        if (readBufferBytes is < 256 or > 65536)
            throw new InvalidOperationException("TcpServer:ReadBufferBytes must be between 256 and 65536.");

        var maxFrameLengthBytes = configuration.GetValue<int?>("Protocol:MaxFrameLengthBytes") ?? 4096;
        if (maxFrameLengthBytes is < 256 or > ushort.MaxValue)
            throw new InvalidOperationException("Protocol:MaxFrameLengthBytes must be between 256 and 65535.");

        var profileCode = configuration["Protocol:ProfileCode"] ?? defaultProfileCode;
        if (string.IsNullOrWhiteSpace(profileCode))
            throw new InvalidOperationException("Protocol:ProfileCode must not be empty.");

        var maxBufferedBytes = configuration.GetValue<int?>("TcpServer:MaxBufferedBytes") ?? 65536;
        if (maxBufferedBytes < maxFrameLengthBytes + readBufferBytes || maxBufferedBytes > 8 * 1024 * 1024)
            throw new InvalidOperationException(
                "TcpServer:MaxBufferedBytes must fit MaxFrameLengthBytes plus ReadBufferBytes and be at most 8388608.");

        return new GatewayRuntimeOptions(
            aesKey,
            tcpPort,
            maxConnections,
            idleTimeoutSeconds,
            readBufferBytes,
            maxBufferedBytes,
            maxFrameLengthBytes,
            profileCode);
    }
}
