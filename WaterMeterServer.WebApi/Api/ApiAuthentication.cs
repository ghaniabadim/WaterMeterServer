using System.Security.Cryptography;
using System.Text;
using Microsoft.AspNetCore.Identity;
using WaterMeterServer.Domain.Entities;
using WaterMeterServer.Domain.Models;
using WaterMeterServer.Domain.Security;

namespace WaterMeterServer.WebApi;

public sealed record LoginRequest(string? Username, string? Password, string? Identifier = null);
public sealed record LoginResponse(
    string AccessToken,
    DateTimeOffset ExpiresAt,
    string Role,
    string? TenantCode,
    bool MustChangePassword);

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
        ApiTokenHash.Compute(token);
}
