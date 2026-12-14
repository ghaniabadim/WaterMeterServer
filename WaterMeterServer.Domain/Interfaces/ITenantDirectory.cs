using WaterMeterServer.Domain.Entities;

namespace WaterMeterServer.Domain.Interfaces;

public sealed record TenantSummary(long Id, string Code, string Name, long? ParentId,
    string Status, string TimeZone, DateTime CreatedAt);

public interface ITenantDirectory
{
    Task<IReadOnlyList<TenantSummary>> ListAsync(CancellationToken cancellationToken);
    Task<TenantMutationResult> CreateAsync(string code, string name, long? parentId,
        TenantStatus status, string timeZone, CancellationToken cancellationToken);
    Task<TenantMutationResult> UpdateAsync(long id, string code, string name, long? parentId,
        TenantStatus status, string timeZone, CancellationToken cancellationToken);
}

public enum TenantMutationError { DuplicateCode, ParentUnavailable, ParentUnavailableForUpdate, ParentMustDiffer, HierarchyCycle, NotFound }

public sealed record TenantMutationResult(TenantMutationError? Error, TenantSummary? Tenant)
{
    public static TenantMutationResult Failed(TenantMutationError error) => new(error, null);
    public static TenantMutationResult Succeeded(TenantSummary tenant) => new(null, tenant);
}
