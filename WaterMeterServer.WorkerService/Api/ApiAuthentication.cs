using System.Collections.Concurrent;
using System.Security.Cryptography;
using System.Text;
using WaterMeterServer.Domain.Models;

namespace WorkerService.Api;

public sealed record LoginRequest(string Username, string Password);
public sealed record LoginResponse(
    string AccessToken,
    DateTimeOffset ExpiresAt,
    ApiRole Role,
    string? TenantCode);

public sealed record ApiCredentialScope(ApiRole Role, string? TenantCode)
{
    public static ApiCredentialScope Create(ApiRole role, string? tenantCode)
    {
        var scope = new ApiCredentialScope(role, string.IsNullOrWhiteSpace(tenantCode) ? null : tenantCode.Trim());
        scope.Validate();
        return scope;
    }

    public void Validate()
    {
        if (!Enum.IsDefined(Role))
            throw new ArgumentException("API role is not supported.");
        if (Role != ApiRole.SystemAdministrator && string.IsNullOrWhiteSpace(TenantCode))
            throw new ArgumentException("Tenant-scoped API roles require a tenant code.");
        if (TenantCode?.Length > 128)
            throw new ArgumentException("Tenant code cannot exceed 128 characters.");
    }
}

public sealed class ApiAuthentication
{
    private readonly string _username;
    private readonly byte[] _password;
    private readonly TimeSpan _tokenLifetime;
    private readonly ApiCredentialScope _scope;
    private readonly ConcurrentDictionary<string, TokenEntry> _tokens = new();

    public ApiAuthentication(
        string username,
        string password,
        ApiCredentialScope scope,
        TimeSpan? tokenLifetime = null)
    {
        if (string.IsNullOrWhiteSpace(username) || string.IsNullOrEmpty(password))
            throw new ArgumentException("API authentication credentials must be configured.");
        scope.Validate();

        _username = username;
        _password = Encoding.UTF8.GetBytes(password);
        _scope = scope;
        _tokenLifetime = tokenLifetime ?? TimeSpan.FromHours(8);
    }

    public bool ValidateCredentials(string username, string password)
    {
        var suppliedUser = Encoding.UTF8.GetBytes(username ?? string.Empty);
        var suppliedPassword = Encoding.UTF8.GetBytes(password ?? string.Empty);
        return CryptographicOperations.FixedTimeEquals(
                   suppliedUser,
                   Encoding.UTF8.GetBytes(_username)) &&
               CryptographicOperations.FixedTimeEquals(suppliedPassword, _password);
    }

    public LoginResponse IssueToken()
    {
        var token = Convert.ToBase64String(RandomNumberGenerator.GetBytes(32))
            .TrimEnd('=')
            .Replace('+', '-')
            .Replace('/', '_');
        var expiresAt = DateTimeOffset.UtcNow.Add(_tokenLifetime);
        _tokens[token] = new TokenEntry(expiresAt, _scope);
        return new LoginResponse(token, expiresAt, _scope.Role, _scope.TenantCode);
    }

    public bool ValidateToken(string token)
        => TryGetTokenScope(token, out _);

    public bool TryGetTokenScope(string token, out ApiCredentialScope? scope)
    {
        scope = null;
        if (!_tokens.TryGetValue(token, out var entry))
            return false;
        if (entry.ExpiresAt <= DateTimeOffset.UtcNow)
        {
            _tokens.TryRemove(token, out _);
            return false;
        }
        scope = entry.Scope;
        return true;
    }

    private sealed record TokenEntry(DateTimeOffset ExpiresAt, ApiCredentialScope Scope);
}
