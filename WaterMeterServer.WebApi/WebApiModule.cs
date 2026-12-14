using Microsoft.AspNetCore.Routing;

namespace WaterMeterServer.WebApi;

public static class WebApiModule
{
    public static IEndpointRouteBuilder MapWaterMeterApi(this IEndpointRouteBuilder endpoints)
    {
        endpoints.MapCommandRequestEndpoints();
        endpoints.MapSmartCommandEndpoints();
        endpoints.MapAuditEventEndpoints();
        endpoints.MapUserEndpoints();
        endpoints.MapTenantEndpoints();
        endpoints.MapRoleDefinitionEndpoints();
        endpoints.MapOperatingUnitEndpoints();
        endpoints.MapLocationEndpoints();
        endpoints.MapSubscriberEndpoints();
        endpoints.MapMeterEndpoints();
        endpoints.MapMeterMonitoringEndpoints();
        endpoints.MapAlertEndpoints();
        endpoints.MapDashboardEndpoints();
        endpoints.MapOperationHistoryEndpoints();
        return endpoints;
    }
}
