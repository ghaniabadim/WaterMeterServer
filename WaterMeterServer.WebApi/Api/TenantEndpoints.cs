using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using NodaTime;
using WaterMeterServer.Domain.Entities;
using WaterMeterServer.Domain.Interfaces;

namespace WaterMeterServer.WebApi;

public static class TenantEndpoints
{
    public static IEndpointRouteBuilder MapTenantEndpoints(this IEndpointRouteBuilder endpoints)
    {
        foreach (var api in new[] { endpoints.MapGroup("/api"), endpoints.MapGroup("/api/v1"), endpoints.MapGroup("/api/v2") })
        {
            api.MapGet("/tenants", async (HttpContext http, ITenantDirectory tenants, CancellationToken ct) =>
            {
                if (!ApiAccessContext.Get(http).IsSystemAdministrator)
                    return Results.StatusCode(StatusCodes.Status403Forbidden);

                return Results.Ok(await tenants.ListAsync(ct));
            });

            api.MapPost("/tenants", async (HttpContext http, TenantRequest request,
                ITenantDirectory tenants, CancellationToken ct) =>
            {
                if (!ApiAccessContext.Get(http).IsSystemAdministrator)
                    return Results.StatusCode(StatusCodes.Status403Forbidden);
                if (!IsValid(request)) return InvalidRequest();
                string code = request.Code!.Trim();
                var result = await tenants.CreateAsync(code, request.Name!.Trim(), request.ParentId,
                    ParseStatus(request.Status!), request.TimeZone!.Trim(), ct);
                if (result.Error is TenantMutationError error) return MutationError(error);
                var tenant = result.Tenant!;

                await ApiAccessContext.AuditSensitiveOperationAsync(http, "tenant.create",
                    $"tenant:{tenant.Id}", new { tenant.Id, tenant.Code, tenant.ParentId }, ct);
                return Results.Created(ApiResourceLocation.For(http, $"tenants/{tenant.Id}"), tenant);
            });

            api.MapPut("/tenants/{id:long}", async (HttpContext http, long id, TenantRequest request,
                ITenantDirectory tenants, CancellationToken ct) =>
            {
                if (!ApiAccessContext.Get(http).IsSystemAdministrator)
                    return Results.StatusCode(StatusCodes.Status403Forbidden);
                if (!IsValid(request)) return InvalidRequest();
                string code = request.Code!.Trim();
                var result = await tenants.UpdateAsync(id, code, request.Name!.Trim(), request.ParentId,
                    ParseStatus(request.Status!), request.TimeZone!.Trim(), ct);
                if (result.Error is TenantMutationError error) return MutationError(error);
                var tenant = result.Tenant!;

                await ApiAccessContext.AuditSensitiveOperationAsync(http, "tenant.update",
                    $"tenant:{id}", new { tenant.Id, tenant.Code, tenant.ParentId, tenant.Status }, ct);
                return Results.Ok(tenant);
            });
        }
        return endpoints;
    }

    private static bool IsValid(TenantRequest request) =>
        !string.IsNullOrWhiteSpace(request.Code) && request.Code.Trim().Length <= 128 &&
        !string.IsNullOrWhiteSpace(request.Name) && request.Name.Trim().Length <= 256 &&
        Enum.TryParse<TenantStatus>(request.Status, true, out _) &&
        !string.IsNullOrWhiteSpace(request.TimeZone) && request.TimeZone.Trim().Length <= 128 &&
        DateTimeZoneProviders.Tzdb.GetZoneOrNull(request.TimeZone.Trim()) is not null;

    private static TenantStatus ParseStatus(string status) => Enum.Parse<TenantStatus>(status, true);

    private static IResult InvalidRequest() => Results.BadRequest(new
    {
        message = "کد، نام، وضعیت یا منطقهٔ زمانی Tenant معتبر نیست."
    });

    private static IResult MutationError(TenantMutationError error) => error switch
    {
        TenantMutationError.DuplicateCode => Results.Conflict(new { message = "کد Tenant تکراری است." }),
        TenantMutationError.ParentUnavailable => Results.BadRequest(new { message = "Tenant والد باید فعال و موجود باشد." }),
        TenantMutationError.ParentUnavailableForUpdate => Results.BadRequest(new { message = "Tenant والد باید فعال و متفاوت از خود Tenant باشد." }),
        TenantMutationError.ParentMustDiffer => Results.BadRequest(new { message = "Tenant والد باید فعال و متفاوت از خود Tenant باشد." }),
        TenantMutationError.HierarchyCycle => Results.BadRequest(new { message = "این تغییر باعث ایجاد چرخه در سلسله‌مراتب Tenant می‌شود." }),
        TenantMutationError.NotFound => Results.NotFound(),
        _ => Results.StatusCode(StatusCodes.Status500InternalServerError)
    };

    public sealed record TenantRequest(string? Code, string? Name, long? ParentId,
        string? Status, string? TimeZone);
}
