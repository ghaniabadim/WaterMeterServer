using WaterMeterServer.Application.Services;
using WaterMeterServer.Domain.Entities;
using WaterMeterServer.Domain.Interfaces;

namespace WaterMeterServer.Application.Tests;

public sealed class TenantDirectoryTests
{
    [Fact]
    public async Task Create_rejects_missing_or_inactive_parent()
    {
        var repository = new FakeTenantRepository(new Tenant { Id = 4, Code = "inactive", Status = TenantStatus.Inactive });
        var service = new TenantDirectory(repository);

        var result = await service.CreateAsync("child", "Child", 4, TenantStatus.Active, "UTC", default);

        Assert.Equal(TenantMutationError.ParentUnavailable, result.Error);
        Assert.Empty(repository.Added);
    }

    [Fact]
    public async Task Update_rejects_hierarchy_cycle()
    {
        var first = new Tenant { Id = 1, Code = "one", ParentId = 2, Status = TenantStatus.Active };
        var second = new Tenant { Id = 2, Code = "two", Status = TenantStatus.Active };
        var repository = new FakeTenantRepository(first, second);
        var service = new TenantDirectory(repository);

        var result = await service.UpdateAsync(2, "two", "Two", 1, TenantStatus.Active, "UTC", default);

        Assert.Equal(TenantMutationError.HierarchyCycle, result.Error);
        Assert.Null(second.ParentId);
        Assert.False(repository.Saved);
    }

    [Fact]
    public async Task Update_rejects_duplicate_code_owned_by_another_tenant()
    {
        var tenant = new Tenant { Id = 2, Code = "two", Status = TenantStatus.Active };
        var repository = new FakeTenantRepository(new Tenant { Id = 1, Code = "one" }, tenant);
        var service = new TenantDirectory(repository);

        var result = await service.UpdateAsync(2, "one", "Two", null, TenantStatus.Active, "UTC", default);

        Assert.Equal(TenantMutationError.DuplicateCode, result.Error);
        Assert.Equal("two", tenant.Code);
        Assert.False(repository.Saved);
    }

    private sealed class FakeTenantRepository(params Tenant[] tenants) : ITenantRepository
    {
        private readonly List<Tenant> _tenants = [.. tenants];
        public List<Tenant> Added { get; } = [];
        public bool Saved { get; private set; }

        public Task<IReadOnlyList<Tenant>> ListAsync(CancellationToken cancellationToken) =>
            Task.FromResult<IReadOnlyList<Tenant>>(_tenants.OrderBy(item => item.Name).ToArray());
        public Task<Tenant?> FindAsync(long id, CancellationToken cancellationToken) =>
            Task.FromResult(_tenants.SingleOrDefault(item => item.Id == id));
        public Task<bool> IsCodeTakenAsync(string code, long? excludingId, CancellationToken cancellationToken) =>
            Task.FromResult(_tenants.Concat(Added).Any(item => item.Code == code && item.Id != excludingId));
        public Task<bool> IsActiveAsync(long id, CancellationToken cancellationToken) =>
            Task.FromResult(_tenants.Any(item => item.Id == id && item.Status == TenantStatus.Active));
        public Task<long?> GetParentIdAsync(long id, CancellationToken cancellationToken) =>
            Task.FromResult(_tenants.SingleOrDefault(item => item.Id == id)?.ParentId);
        public void Add(Tenant tenant) => Added.Add(tenant);
        public Task<bool> SaveChangesAsync(CancellationToken cancellationToken)
        {
            Saved = true;
            foreach (var tenant in Added)
            {
                tenant.Id = _tenants.Count == 0 ? 1 : _tenants.Max(item => item.Id) + 1;
                _tenants.Add(tenant);
            }
            Added.Clear();
            return Task.FromResult(true);
        }
    }
}
