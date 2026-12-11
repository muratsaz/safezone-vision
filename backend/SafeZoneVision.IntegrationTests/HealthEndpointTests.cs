using System.Net;
using System.Text.Json;
using SafeZoneVision.IntegrationTests.Infrastructure;
using Xunit;

namespace SafeZoneVision.IntegrationTests;

[Collection(SafeZoneTestCollection.Name)]
public sealed class HealthEndpointTests
{
    private readonly SafeZoneApiFactory _factory;

    public HealthEndpointTests(SafeZoneApiFactory factory)
    {
        _factory = factory;
    }

    [Fact]
    public async Task Health_Returns200Healthy_WithoutLeakingSensitiveDetails()
    {
        using HttpClient client = _factory.CreateClient();
        HttpResponseMessage response = await client.GetAsync("/health");

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);

        string rawJson = await response.Content.ReadAsStringAsync();
        using JsonDocument doc = JsonDocument.Parse(rawJson);
        JsonElement root = doc.RootElement;

        Assert.Equal("Healthy", root.GetProperty("status").GetString());
        Assert.Equal("Connected", root.GetProperty("database").GetString());
        Assert.True(root.TryGetProperty("timestampUtc", out _));

        // Ensure no connection string, password, or server address is leaked
        Assert.DoesNotContain("Password", rawJson, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("14333", rawJson, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("SafeZoneVisionDb", rawJson, StringComparison.OrdinalIgnoreCase);
    }
}
