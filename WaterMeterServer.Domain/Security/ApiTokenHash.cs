using System.Security.Cryptography;
using System.Text;

namespace WaterMeterServer.Domain.Security;

public static class ApiTokenHash
{
    public static string Compute(string token) =>
        Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(token)));
}
