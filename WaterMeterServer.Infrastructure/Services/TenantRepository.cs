using Microsoft.EntityFrameworkCore;
using Npgsql;
using WaterMeterServer.Domain.Entities;
using WaterMeterServer.Domain.Interfaces;
using WaterMeterServer.Infrastructure.Persistence;

namespace WaterMeterServer.Infrastructure.Services;

public sealed class TenantRepository(WaterMeterDbContext db) : ITenantRepository
{
    public async Task<IReadOnlyList<Tenant>> ListAsync(CancellationToken cancellationToken) =>
        await db.Tenants.AsNoTracking().OrderBy(item => item.Name).ToListAsync(cancellationToken);

    public Task<Tenant?> FindAsync(long id, CancellationToken cancellationToken) =>
        db.Tenants.SingleOrDefaultAsync(item => item.Id == id, cancellationToken);

    public Task<bool> IsCodeTakenAsync(string code, long? excludingId, CancellationToken cancellationToken) =>
        db.Tenants.AnyAsync(item => item.Code == code && (excludingId == null || item.Id != excludingId), cancellationToken);

    public Task<bool> IsActiveAsync(long id, CancellationToken cancellationToken) =>
        db.Tenants.AnyAsync(item => item.Id == id && item.Status == TenantStatus.Active, cancellationToken);

    public Task<long?> GetParentIdAsync(long id, CancellationToken cancellationToken) =>
        db.Tenants.AsNoTracking().Where(item => item.Id == id)
            .Select(item => item.ParentId).SingleOrDefaultAsync(cancellationToken);

    public void Add(Tenant tenant) => db.Tenants.Add(tenant);

    public async Task<bool> SaveChangesAsync(CancellationToken cancellationToken)
    {
        try
        {
            await db.SaveChangesAsync(cancellationToken);
            return true;
        }
        catch (DbUpdateException exception) when
            (exception.InnerException is PostgresException { SqlState: PostgresErrorCodes.UniqueViolation })
        {
            return false;
        }
    }
}
