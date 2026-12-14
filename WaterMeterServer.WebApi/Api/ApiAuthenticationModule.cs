using WaterMeterServer.Domain.Models;

namespace WaterMeterServer.WebApi;

/// <summary>Configures bootstrap credentials and API keys used by the WebAPI authentication pipeline.</summary>
public static class ApiAuthenticationModule
{
    public static void AddAuthentication(IServiceCollection services, IConfiguration configuration)
    {
        var apiKeyOptions = new List<ApiKeyOptions>();
        var apiKey = configuration["Api:ApiKey"];
        var authUsername = configuration["Auth:InitialUsername"];
        var authPassword = configuration["Auth:InitialPassword"];
        if (string.IsNullOrWhiteSpace(authUsername) || string.IsNullOrWhiteSpace(authPassword))
            throw new InvalidOperationException("Auth__InitialUsername and Auth__InitialPassword must be configured.");
        if (authPassword.Length is < 12 or > 256)
            throw new InvalidOperationException("Auth__InitialPassword must contain between 12 and 256 characters.");

        var loginScope = ReadCredentialScope(configuration, "Auth:InitialRole", "Auth:InitialTenantCode", "SystemAdministrator");
        var apiKeyScope = string.IsNullOrWhiteSpace(apiKey)
            ? null
            : ReadCredentialScope(configuration, "Api:Role", "Api:TenantCode");
        if (!string.IsNullOrWhiteSpace(apiKey))
            apiKeyOptions.Add(new ApiKeyOptions(apiKey, apiKeyScope!));
        var adminApiKey = configuration["Api:AdminApiKey"];
        if (!string.IsNullOrWhiteSpace(adminApiKey))
            apiKeyOptions.Add(new ApiKeyOptions(adminApiKey,
                ApiCredentialScope.Create(ApiRole.SystemAdministrator, null)));
        if (loginScope.Role != ApiRole.SystemAdministrator && string.IsNullOrWhiteSpace(adminApiKey))
            throw new InvalidOperationException(
                "Configure Auth__InitialRole=SystemAdministrator or provide Api__AdminApiKey so a system administrator can manage users.");

        services.AddSingleton(new ApiAuthentication(authUsername, authPassword, loginScope));
        services.AddSingleton<IReadOnlyList<ApiKeyOptions>>(apiKeyOptions);
    }

    private static ApiCredentialScope ReadCredentialScope(
        IConfiguration configuration, string roleKey, string tenantCodeKey, string defaultRole = "TenantOperator")
    {
        var roleName = configuration[roleKey] ?? defaultRole;
        if (!Enum.TryParse<ApiRole>(roleName, true, out var role) || !Enum.IsDefined(role))
            throw new InvalidOperationException($"{roleKey} must be TenantReader, TenantOperator, or SystemAdministrator.");
        try
        {
            return ApiCredentialScope.Create(role, configuration[tenantCodeKey]);
        }
        catch (ArgumentException ex)
        {
            throw new InvalidOperationException(
                $"{tenantCodeKey} must identify one active tenant unless the configured role is SystemAdministrator.", ex);
        }
    }
}

public sealed record ApiKeyOptions(string Value, ApiCredentialScope Scope);
