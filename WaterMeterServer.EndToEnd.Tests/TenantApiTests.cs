using System.Net;
using System.Net.Http.Json;
using System.Text.Json;

namespace WaterMeterServer.EndToEnd.Tests;

public sealed class TenantApiTests
{
    [Fact]
    public async Task System_administrator_can_create_list_and_update_tenant_hierarchy()
    {
        var baseUrl = Environment.GetEnvironmentVariable("TEST_WORKER_HTTP_BASE_URL");
        var adminApiKey = Environment.GetEnvironmentVariable("TEST_WORKER_ADMIN_API_KEY");
        if (string.IsNullOrWhiteSpace(baseUrl) || string.IsNullOrWhiteSpace(adminApiKey))
            throw new InvalidOperationException("E2E worker URL and administrator API key must be configured.");
        using var client = new HttpClient { BaseAddress = new Uri(baseUrl) };
        client.DefaultRequestHeaders.Add("X-Api-Key", adminApiKey);

        var readerApiKey = Environment.GetEnvironmentVariable("TEST_WORKER_API_KEY");
        if (!string.IsNullOrWhiteSpace(readerApiKey))
        {
            using var reader = new HttpClient { BaseAddress = new Uri(baseUrl) };
            reader.DefaultRequestHeaders.Add("X-Api-Key", readerApiKey);
            using var forbiddenResponse = await reader.GetAsync("/api/v1/tenants");
            Assert.Equal(HttpStatusCode.Forbidden, forbiddenResponse.StatusCode);
        }

        var code = $"e2e-{Guid.NewGuid():N}";
        using var createResponse = await client.PostAsJsonAsync("/api/v1/tenants", new
        {
            code,
            name = "E2E Tenant",
            parentId = (long?)null,
            status = "Active",
            timeZone = "Asia/Tehran"
        });
        Assert.Equal(HttpStatusCode.Created, createResponse.StatusCode);
        using var createJson = JsonDocument.Parse(await createResponse.Content.ReadAsStringAsync());
        var tenantId = createJson.RootElement.GetProperty("id").GetInt64();

        using var duplicateResponse = await client.PostAsJsonAsync("/api/v1/tenants", new
        {
            code,
            name = "Duplicate Tenant",
            parentId = (long?)null,
            status = "Active",
            timeZone = "Asia/Tehran"
        });
        Assert.Equal(HttpStatusCode.Conflict, duplicateResponse.StatusCode);

        var childCode = $"e2e-child-{Guid.NewGuid():N}";
        using var childResponse = await client.PostAsJsonAsync("/api/v1/tenants", new
        {
            code = childCode,
            name = "E2E Child Tenant",
            parentId = (long?)tenantId,
            status = "Active",
            timeZone = "Asia/Tehran"
        });
        Assert.Equal(HttpStatusCode.Created, childResponse.StatusCode);
        using var childJson = JsonDocument.Parse(await childResponse.Content.ReadAsStringAsync());
        var childId = childJson.RootElement.GetProperty("id").GetInt64();

        using var cycleResponse = await client.PutAsJsonAsync($"/api/v1/tenants/{tenantId}", new
        {
            code,
            name = "E2E Tenant",
            parentId = (long?)childId,
            status = "Active",
            timeZone = "Asia/Tehran"
        });
        Assert.Equal(HttpStatusCode.BadRequest, cycleResponse.StatusCode);

        using var listResponse = await client.GetAsync("/api/v1/tenants");
        Assert.Equal(HttpStatusCode.OK, listResponse.StatusCode);
        using var listJson = JsonDocument.Parse(await listResponse.Content.ReadAsStringAsync());
        Assert.Contains(listJson.RootElement.EnumerateArray(), item =>
            item.GetProperty("id").GetInt64() == tenantId &&
            item.GetProperty("timeZone").GetString() == "Asia/Tehran");

        using var updateResponse = await client.PutAsJsonAsync($"/api/v1/tenants/{tenantId}", new
        {
            code,
            name = "E2E Tenant Updated",
            parentId = (long?)null,
            status = "Suspended",
            timeZone = "UTC"
        });
        Assert.Equal(HttpStatusCode.OK, updateResponse.StatusCode);
        using var updateJson = JsonDocument.Parse(await updateResponse.Content.ReadAsStringAsync());
        Assert.Equal("E2E Tenant Updated", updateJson.RootElement.GetProperty("name").GetString());
        Assert.Equal("Suspended", updateJson.RootElement.GetProperty("status").GetString());
        Assert.Equal("UTC", updateJson.RootElement.GetProperty("timeZone").GetString());
    }
}
