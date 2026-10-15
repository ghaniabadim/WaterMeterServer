using System.Buffers;
using System.Security.Cryptography;
using WaterMeterServer.Infrastructure.Security;
using WaterMeterServer.Protocol;

namespace WaterMeterServer.Protocol.Tests;

public sealed class FrameParserBoundaryTests
{
    private const string AesKey = "676F6C64636172643030323530323533";
    private const string OfficialUpgradeStatusFrame =
        "680400002A030111FD9AB856F2570A134F1B74E32857B4ABF31D22577BCC83AE8C64A776B9C87D4D7E16";

    [Fact]
    public void TryParse_RetainsIncompleteFrameUntilAllBytesArrive()
    {
        byte[] raw = Convert.FromHexString(OfficialUpgradeStatusFrame);
        byte[] partial = raw[..^1];
        var buffer = new ReadOnlySequence<byte>(partial);
        var parser = CreateParser();

        Assert.False(parser.TryParse(ref buffer, out _, out _));
        Assert.Equal(partial.Length, buffer.Length);

        byte[] completed = [.. partial, raw[^1]];
        buffer = new ReadOnlySequence<byte>(completed);
        Assert.True(parser.TryParse(ref buffer, out var frame, out _));
        Assert.NotNull(frame);
        Assert.Equal(0, buffer.Length);
    }

    [Fact]
    public void TryParse_HandlesTwoCoalescedFramesOneAtATime()
    {
        byte[] raw = Convert.FromHexString(OfficialUpgradeStatusFrame);
        byte[] joined = [.. raw, .. raw];
        var buffer = new ReadOnlySequence<byte>(joined);
        var parser = CreateParser();

        Assert.True(parser.TryParse(ref buffer, out var first, out _));
        Assert.NotNull(first);
        Assert.Equal(raw.Length, buffer.Length);
        Assert.True(parser.TryParse(ref buffer, out var second, out _));
        Assert.NotNull(second);
        Assert.Equal(0, buffer.Length);
    }

    [Fact]
    public void TryParse_SkipsNoiseBeforeHead()
    {
        byte[] raw = Convert.FromHexString(OfficialUpgradeStatusFrame);
        byte[] joined = [0x00, 0x7F, 0x55, .. raw];
        var buffer = new ReadOnlySequence<byte>(joined);
        var parser = CreateParser();

        Assert.True(parser.TryParse(ref buffer, out var frame, out _));
        Assert.NotNull(frame);
        Assert.Equal(0, buffer.Length);
    }

    [Fact]
    public void TryParse_RejectsDeclaredLengthAboveConfiguredMaximumBeforeBufferingPayload()
    {
        var parser = new FrameParser(new AesCryptoService(AesKey), maximumFrameLength: 48);
        var buffer = new ReadOnlySequence<byte>([0x68, 0x04, 0x00, 0x00, 0x40, 0x01, 0x00, 0x00, 0x00, 0x00]);

        Assert.False(parser.TryParse(ref buffer, out _, out _, out var failureReason));
        Assert.Equal("Invalid frame length: 64.", failureReason);
        Assert.Equal(9, buffer.Length);
        Assert.Equal(48, parser.MaximumFrameLength);
    }

    [Fact]
    public void TryParse_RejectsBadCrcAndTail()
    {
        var parser = CreateParser();

        byte[] badCrc = Convert.FromHexString(OfficialUpgradeStatusFrame);
        badCrc[^3] ^= 0x01;
        var crcBuffer = new ReadOnlySequence<byte>(badCrc);
        Assert.False(parser.TryParse(ref crcBuffer, out _, out _, out string? crcReason));
        Assert.Contains("CRC mismatch", crcReason);

        byte[] badTail = Convert.FromHexString(OfficialUpgradeStatusFrame);
        badTail[^1] ^= 0x01;
        var tailBuffer = new ReadOnlySequence<byte>(badTail);
        Assert.False(parser.TryParse(ref tailBuffer, out _, out _, out string? tailReason));
        Assert.Equal("Invalid frame tail.", tailReason);
    }

    [Theory]
    [InlineData(1, 0xFF)]
    [InlineData(2, 0x01)]
    [InlineData(6, 0x03)]
    public void TryParse_RejectsUnsupportedOuterHeaderFields(int offset, byte value)
    {
        byte[] raw = Convert.FromHexString(OfficialUpgradeStatusFrame);
        raw[offset] = value;
        var buffer = new ReadOnlySequence<byte>(raw);

        Assert.False(CreateParser().TryParse(ref buffer, out _, out _, out var reason));
        Assert.Contains("Invalid header fields", reason);
    }

    [Fact]
    public void TryParse_RejectsInvalidPkcs7PaddingAfterValidCrc()
    {
        byte[] key = Convert.FromHexString(AesKey);
        byte[] ciphertext;
        using (var aes = Aes.Create())
        {
            aes.Key = key;
            aes.Mode = CipherMode.ECB;
            aes.Padding = PaddingMode.None;
            using var encryptor = aes.CreateEncryptor();
            ciphertext = encryptor.TransformFinalBlock(new byte[16], 0, 16);
        }

        byte[] raw = new byte[26];
        raw[0] = 0x68;
        raw[1] = 0x04;
        raw[2] = 0x00;
        raw[4] = (byte)raw.Length;
        raw[5] = 0x01;
        raw[6] = 0x01;
        ciphertext.CopyTo(raw, 7);
        ushort crc = Crc16.Calculate(raw.AsSpan(5, raw.Length - 8));
        raw[^3] = (byte)(crc >> 8);
        raw[^2] = (byte)crc;
        raw[^1] = 0x16;

        var buffer = new ReadOnlySequence<byte>(raw);
        Assert.False(CreateParser().TryParse(ref buffer, out _, out _, out string? reason));
        Assert.Equal("AES payload decryption failed.", reason);
    }

    [Fact]
    public void TryParse_DoesNotThrowForDeterministicRandomFramesWithValidCrc()
    {
        var parser = CreateParser();
        var random = new Random(0x5E5510);

        for (int iteration = 0; iteration < 2_000; iteration++)
        {
            int blockCount = random.Next(1, 9);
            int totalLength = 10 + blockCount * 16;
            byte[] raw = new byte[totalLength];
            random.NextBytes(raw);
            raw[0] = 0x68;
            raw[4] = (byte)totalLength;
            ushort crc = Crc16.Calculate(raw.AsSpan(5, raw.Length - 8));
            raw[^3] = (byte)(crc >> 8);
            raw[^2] = (byte)crc;
            raw[^1] = 0x16;

            Exception? exception = Record.Exception(() => ParseOne(parser, raw));
            Assert.True(exception is null,
                $"Iteration {iteration} threw {exception?.GetType().Name}: {exception?.Message}");
        }
    }

    [Fact]
    public void Crc16_MatchesAppendixCAlgorithmVector()
    {
        Assert.Equal(0x31C3, Crc16.Calculate("123456789"u8));
    }

    private static FrameParser CreateParser() =>
        new(new AesCryptoService(AesKey));

    private static void ParseOne(FrameParser parser, byte[] raw)
    {
        var buffer = new ReadOnlySequence<byte>(raw);
        parser.TryParse(ref buffer, out _, out _, out _);
    }
}
