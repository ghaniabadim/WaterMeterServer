using Microsoft.Extensions.Configuration;

namespace WaterMeterServer.Configuration;

/// <summary>Validated browser-origin and login rate-limit settings.</summary>
public sealed class ApiTrafficOptions
{
    public IReadOnlyList<string> AllowedOrigins { get; }
    public int LoginRateLimitPermitLimit { get; }

    private ApiTrafficOptions(IReadOnlyList<string> allowedOrigins, int loginRateLimitPermitLimit)
    {
        AllowedOrigins = allowedOrigins;
        LoginRateLimitPermitLimit = loginRateLimitPermitLimit;
    }

    public static ApiTrafficOptions Read(IConfiguration configuration)
    {
        var allowedOrigins = configuration.GetSection("Api:AllowedOrigins").Get<string[]>() ?? Array.Empty<string>();
        if (allowedOrigins.Length == 0)
            throw new InvalidOperationException("Api__AllowedOrigins__0 must be configured.");

        var loginPermitLimit = configuration.GetValue<int?>("Api:LoginRateLimitPermitLimit") ?? 10;
        if (loginPermitLimit is < 1 or > 1000)
            throw new InvalidOperationException("Api:LoginRateLimitPermitLimit must be between 1 and 1000.");

        return new ApiTrafficOptions(Array.AsReadOnly(allowedOrigins), loginPermitLimit);
    }
}
