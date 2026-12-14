using WaterMeterServer.Domain.Entities;

namespace WaterMeterServer.Domain.Interfaces;

public interface ITenantRepository
{
    Task<IReadOnlyList<Tenant>> ListAsync(CancellationToken cancellationToken);
    Task<Tenant?> FindAsync(long id, CancellationToken cancellationToken);
    Task<bool> IsCodeTakenAsync(string code, long? excludingId, CancellationToken cancellationToken);
    Task<bool> IsActiveAsync(long id, CancellationToken cancellationToken);
    Task<long?> GetParentIdAsync(long id, CancellationToken cancellationToken);
    void Add(Tenant tenant);
    Task<bool> SaveChangesAsync(CancellationToken cancellationToken);
}
