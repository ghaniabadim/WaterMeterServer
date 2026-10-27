using System.Text;
using WaterMeterServer.Protocol;

namespace WaterMeterServer.Protocol.Tests;

public sealed class RemoteDataObjectRulesTests
{
    [Fact]
    public void Apn_write_accepts_fixed_length_ascii_and_rejects_non_ascii()
    {
        var valid = new byte[32];
        Encoding.ASCII.GetBytes("internet.example").CopyTo(valid, 0);
        Assert.True(RemoteDataObjectRules.IsValidWritePayload(0x2012, valid, out _));

        valid[0] = 0xFF;
        Assert.False(RemoteDataObjectRules.IsValidWritePayload(0x2012, valid, out _));
    }

    [Fact]
    public void Server_destination_write_requires_nul_padded_ipv4_and_port()
    {
        var valid = new byte[18];
        Encoding.ASCII.GetBytes("127.0.0.1").CopyTo(valid, 0);
        valid[16] = 0x01;
        valid[17] = 0xF6;
        Assert.True(RemoteDataObjectRules.IsValidWritePayload(0x2007, valid, out _));

        Array.Clear(valid);
        Encoding.ASCII.GetBytes("2001:db8::1").CopyTo(valid, 0);
        Assert.False(RemoteDataObjectRules.IsValidWritePayload(0x2007, valid, out _));
    }
}
