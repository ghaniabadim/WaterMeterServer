using System.Security.Cryptography;
using System.Text;
using Microsoft.AspNetCore.Identity;
using WaterMeterServer.Domain.Entities;
using WaterMeterServer.Domain.Models;

namespace WorkerService.Api;

public sealed record LoginRequest(string? Username, string? Password, string? Identifier = null);
public sealed record LoginResponse(
    string AccessToken,
    DateTimeOffset ExpiresAt,
    string Role,
    string? TenantCode,
    bool MustChangePassword);

public sealed record ApiCredentialScope(ApiRole Role, string? TenantCode, long? UserId = null,
    string? RoleCode = null, IReadOnlySet<string>? Permissions = null)
{
    public static ApiCredentialScope Create(ApiRole role, string? tenantCode, long? userId = null,
        string? roleCode = null, IReadOnlySet<string>? permissions = null)
    {
        if (permissions is null && string.IsNullOrWhiteSpace(roleCode))
            permissions = ApiPermissionPolicy.LegacyPermissions(role);
        var scope = new ApiCredentialScope(
            role,
            string.IsNullOrWhiteSpace(tenantCode) ? null : tenantCode.Trim(),
            userId, roleCode, permissions);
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
        if (UserId is <= 0)
            throw new ArgumentException("API user id must be positive.");
    }
}

public sealed class ApiAuthentication
{
    private readonly string _normalizedUsername;
    private readonly byte[] _password;
    private readonly TimeSpan _tokenLifetime;
    private readonly PasswordHasher<ApiUser> _passwordHasher = new();

    public ApiCredentialScope BootstrapScope { get; }

    public ApiAuthentication(
        string username,
        string password,
        ApiCredentialScope scope,
        TimeSpan? tokenLifetime = null)
    {
        if (string.IsNullOrWhiteSpace(username) || string.IsNullOrEmpty(password))
            throw new ArgumentException("API authentication credentials must be configured.");
        if (password.Length is < 12 or > 256)
            throw new ArgumentException("Bootstrap password must be between 12 and 256 characters.");
        scope.Validate();

        _normalizedUsername = NormalizeUsername(username);
        _password = Encoding.UTF8.GetBytes(password);
        BootstrapScope = scope;
        _tokenLifetime = tokenLifetime ?? TimeSpan.FromHours(8);
    }

    public bool ValidateBootstrapCredentials(string username, string password)
    {
        var suppliedUser = Encoding.UTF8.GetBytes(NormalizeUsername(username));
        var suppliedPassword = Encoding.UTF8.GetBytes(password ?? string.Empty);
        return CryptographicOperations.FixedTimeEquals(
                   suppliedUser, Encoding.UTF8.GetBytes(_normalizedUsername)) &&
               CryptographicOperations.FixedTimeEquals(suppliedPassword, _password);
    }

    public string HashPassword(ApiUser user, string password) =>
        _passwordHasher.HashPassword(user, password);

    public PasswordVerificationResult VerifyPassword(ApiUser user, string password) =>
        _passwordHasher.VerifyHashedPassword(user, user.PasswordHash, password);

    public (string Token, DateTimeOffset ExpiresAt) CreateAccessToken()
    {
        var token = Convert.ToBase64String(RandomNumberGenerator.GetBytes(32))
            .TrimEnd('=')
            .Replace('+', '-')
            .Replace('/', '_');
        return (token, DateTimeOffset.UtcNow.Add(_tokenLifetime));
    }

    public static string NormalizeUsername(string username) =>
        (username ?? string.Empty).Trim().ToUpperInvariant();

    public static string HashAccessToken(string token) =>
        Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(token)));
}
