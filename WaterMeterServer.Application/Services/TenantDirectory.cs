using WaterMeterServer.Domain.Entities;
using WaterMeterServer.Domain.Interfaces;

namespace WaterMeterServer.Application.Services;

public sealed class TenantDirectory(ITenantRepository repository) : ITenantDirectory
{
    public async Task<IReadOnlyList<TenantSummary>> ListAsync(CancellationToken cancellationToken) =>
        (await repository.ListAsync(cancellationToken))
        .Select(ToSummary).ToArray();

    public async Task<TenantMutationResult> CreateAsync(string code, string name, long? parentId,
        TenantStatus status, string timeZone, CancellationToken cancellationToken)
    {
        if (await repository.IsCodeTakenAsync(code, null, cancellationToken))
            return TenantMutationResult.Failed(TenantMutationError.DuplicateCode);
        if (parentId is long parent && !await repository.IsActiveAsync(parent, cancellationToken))
            return TenantMutationResult.Failed(TenantMutationError.ParentUnavailable);

        var tenant = new Tenant
        {
            Code = code, Name = name, ParentId = parentId, Status = status,
            TimeZone = timeZone, CreatedAt = DateTime.UtcNow
        };
        repository.Add(tenant);
        if (!await repository.SaveChangesAsync(cancellationToken))
            return TenantMutationResult.Failed(TenantMutationError.DuplicateCode);
        return TenantMutationResult.Succeeded(ToSummary(tenant));
    }

    public async Task<TenantMutationResult> UpdateAsync(long id, string code, string name, long? parentId,
        TenantStatus status, string timeZone, CancellationToken cancellationToken)
    {
        var tenant = await repository.FindAsync(id, cancellationToken);
        if (tenant is null) return TenantMutationResult.Failed(TenantMutationError.NotFound);
        if (await repository.IsCodeTakenAsync(code, id, cancellationToken))
            return TenantMutationResult.Failed(TenantMutationError.DuplicateCode);
        if (parentId == id)
            return TenantMutationResult.Failed(TenantMutationError.ParentMustDiffer);
        if (parentId is long parent && !await repository.IsActiveAsync(parent, cancellationToken))
            return TenantMutationResult.Failed(TenantMutationError.ParentUnavailableForUpdate);
        if (parentId is long candidate && await WouldCreateCycleAsync(id, candidate, cancellationToken))
            return TenantMutationResult.Failed(TenantMutationError.HierarchyCycle);

        tenant.Code = code;
        tenant.Name = name;
        tenant.ParentId = parentId;
        tenant.Status = status;
        tenant.TimeZone = timeZone;
        if (!await repository.SaveChangesAsync(cancellationToken))
            return TenantMutationResult.Failed(TenantMutationError.DuplicateCode);
        return TenantMutationResult.Succeeded(ToSummary(tenant));
    }

    private async Task<bool> WouldCreateCycleAsync(long tenantId, long proposedParentId, CancellationToken cancellationToken)
    {
        var visited = new HashSet<long>();
        long? currentId = proposedParentId;
        while (currentId is long value)
        {
            if (value == tenantId || !visited.Add(value)) return true;
            currentId = await repository.GetParentIdAsync(value, cancellationToken);
        }
        return false;
    }

    private static TenantSummary ToSummary(Tenant tenant) => new(tenant.Id, tenant.Code, tenant.Name,
        tenant.ParentId, tenant.Status.ToString(), tenant.TimeZone, tenant.CreatedAt);
}
