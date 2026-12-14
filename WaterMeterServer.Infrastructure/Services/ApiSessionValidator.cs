using Microsoft.EntityFrameworkCore;
using WaterMeterServer.Domain.Interfaces;
using WaterMeterServer.Domain.Models;
using WaterMeterServer.Domain.Security;
using WaterMeterServer.Infrastructure.Persistence;

namespace WaterMeterServer.Infrastructure.Services;

public sealed class ApiSessionValidator(WaterMeterDbContext db) : IApiSessionValidator
{
    public async Task<ApiSessionIdentity?> ValidateAsync(string token, CancellationToken cancellationToken)
    {
        if (token.Length > 128)
            return null;

        var tokenHash = ApiTokenHash.Compute(token);
        var session = await db.ApiUserSessions.AsNoTracking()
            .Include(item => item.User)
            .ThenInclude(user => user.Tenant)
            .Include(item => item.User)
            .ThenInclude(user => user.RoleDefinition)
            .SingleOrDefaultAsync(item => item.TokenHash == tokenHash &&
                item.RevokedAt == null && item.ExpiresAt > DateTime.UtcNow,
                cancellationToken);
        if (session is null || !session.User.IsActive || session.User.IsPendingReview ||
            session.User.IsArchived || !Enum.IsDefined(session.User.Role) ||
            (session.User.Role != ApiRole.SystemAdministrator && session.User.Tenant is null))
            return null;

        var scope = ApiCredentialScope.Create(
            session.User.Role,
            session.User.Tenant?.Code,
            session.UserId,
            session.User.RoleDefinition?.Code,
            session.User.RoleDefinition?.Permissions.ToHashSet(StringComparer.OrdinalIgnoreCase));
        return new ApiSessionIdentity(scope, session.User.MustChangePassword);
    }
}
