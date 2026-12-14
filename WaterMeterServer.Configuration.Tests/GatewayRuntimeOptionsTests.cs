using Microsoft.Extensions.Configuration;
using WaterMeterServer.Configuration;

namespace WaterMeterServer.Configuration.Tests;

public sealed class GatewayRuntimeOptionsTests
{
    [Fact]
    public void Read_UsesExistingDefaultsAndConfiguredProtocolProfile()
    {
        var options = GatewayRuntimeOptions.Read(Configuration(("Protocol:AesKey", "test-secret")), "default-profile");

        Assert.Equal(502, options.TcpPort);
        Assert.Equal(1000, options.MaxConnections);
        Assert.Equal(300, options.IdleTimeoutSeconds);
        Assert.Equal(4096, options.ReadBufferBytes);
        Assert.Equal(65536, options.MaxBufferedBytes);
        Assert.Equal(4096, options.MaxFrameLengthBytes);
        Assert.Equal("default-profile", options.ProfileCode);
        Assert.Equal("test-secret", options.AesKey);
        Assert.DoesNotContain("test-secret", options.ToString());
    }

    [Fact]
    public void Read_RejectsMissingEncryptionSecret()
    {
        var exception = Assert.Throws<InvalidOperationException>(
            () => GatewayRuntimeOptions.Read(Configuration(), "profile"));

        Assert.Contains("Protocol__AesKey", exception.Message);
    }

    [Theory]
    [InlineData("TcpServer:Port", "0")]
    [InlineData("TcpServer:MaxConnections", "0")]
    [InlineData("TcpServer:IdleTimeoutSeconds", "0")]
    [InlineData("TcpServer:ReadBufferBytes", "255")]
    [InlineData("Protocol:MaxFrameLengthBytes", "255")]
    public void Read_RejectsOutOfRangeTransportAndFrameSettings(string key, string value)
    {
        var exception = Assert.Throws<InvalidOperationException>(() => GatewayRuntimeOptions.Read(
            Configuration(("Protocol:AesKey", "test-secret"), (key, value)), "profile"));

        Assert.Contains(key.Split(':')[0], exception.Message);
    }

    [Fact]
    public void Read_RejectsBufferThatCannotHoldAFrameAndReadChunk()
    {
        var exception = Assert.Throws<InvalidOperationException>(() => GatewayRuntimeOptions.Read(
            Configuration(
                ("Protocol:AesKey", "test-secret"),
                ("Protocol:MaxFrameLengthBytes", "4096"),
                ("TcpServer:ReadBufferBytes", "4096"),
                ("TcpServer:MaxBufferedBytes", "8191")),
            "profile"));

        Assert.Contains("MaxBufferedBytes", exception.Message);
    }

    private static IConfiguration Configuration(params (string Key, string Value)[] values) =>
        new ConfigurationBuilder()
            .AddInMemoryCollection(values.ToDictionary(item => item.Key, item => (string?)item.Value))
            .Build();
}
