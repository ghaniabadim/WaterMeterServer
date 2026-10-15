using WaterMeterServer.Protocol;

namespace WaterMeterServer.Protocol.Tests;

public sealed class MeterIdentificationPayloadParserTests
{
    [Theory]
    [InlineData("000000000001", "000000000001")]
    [InlineData("012345678901", "012345678901")]
    public void ParseB064_DecodesSixBytesOfPackedBcd(string payloadHex, string expected)
    {
        string result = MeterIdentificationPayloadParser.ParseB064(Convert.FromHexString(payloadHex));

        Assert.Equal(expected, result);
    }

    [Theory]
    [InlineData("1234567890")]
    [InlineData("12345678901234")]
    public void ParseB064_RejectsWrongLength(string payloadHex)
    {
        Assert.Throws<ArgumentException>(() =>
            MeterIdentificationPayloadParser.ParseB064(Convert.FromHexString(payloadHex)));
    }

    [Theory]
    [InlineData("00000000000A")]
    [InlineData("00000000001F")]
    public void ParseB064_RejectsInvalidBcdDigit(string payloadHex)
    {
        Assert.Throws<ArgumentException>(() =>
            MeterIdentificationPayloadParser.ParseB064(Convert.FromHexString(payloadHex)));
    }
}
