using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.AspNetCore.Hosting;
using Microsoft.Extensions.DependencyInjection;
using Pingra.Integration.Tests.Fixtures;

namespace Pingra.Integration.Tests.Api;

/// <summary>
/// Public health answers say only how the API is (C1). What each check found is for operators, on the management port
/// (Management:Port, off by default), which also serves the metrics.
/// </summary>
[Collection(ApiCollection.Name)]
public sealed class HealthEndpointTests(ApiFixture fixture)
{
    private const int Public = 8080;
    private const int Management = 8081;

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private Task<PingraApiFactory> StartAsync(int? managementPort = Management, string? redis = null) => fixture.CreateFactoryAsync(
        redisConnectionString: redis,
        settings: managementPort is { } port ? new() { ["Management:Port"] = port.ToString(System.Globalization.CultureInfo.InvariantCulture) } : null,
        configureServices: services => services.AddSingleton<IStartupFilter, TestLocalPort>());

    private static async Task<HttpResponseMessage> GetAsync(PingraApiFactory factory, string path, int port)
    {
        using var client = factory.CreateClient();
        using var request = new HttpRequestMessage(HttpMethod.Get, path);
        request.Headers.Add(TestLocalPort.Header, port.ToString(System.Globalization.CultureInfo.InvariantCulture));
        return await client.SendAsync(request, Ct);
    }

    private static async Task<JsonElement> BodyAsync(HttpResponseMessage response) =>
        await response.Content.ReadFromJsonAsync<JsonElement>(Ct);

    /// <summary>The status, and nothing else: no names, descriptions or timings of the checks.</summary>
    private static async Task AssertOnlyStatusAsync(HttpResponseMessage response, string status)
    {
        var body = await BodyAsync(response);
        Assert.Equal([("status", status)], body.EnumerateObject().Select(p => (p.Name, p.Value.GetString())));
        Assert.Equal("no-store", response.Headers.CacheControl?.ToString());
    }

    [Fact]
    public async Task Live_is_healthy_without_checking_dependencies()
    {
        await using var factory = await StartAsync(redis: "127.0.0.1:1,connectTimeout=500,abortConnect=false");
        var response = await GetAsync(factory, "/health/live", Public);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        await AssertOnlyStatusAsync(response, "Healthy");
    }

    [Fact]
    public async Task Ready_without_a_worker_is_degraded_but_ready()
    {
        await using var factory = await StartAsync();
        var response = await GetAsync(factory, "/health/ready", Public);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        await AssertOnlyStatusAsync(response, "Degraded");
    }

    [Fact]
    public async Task Ready_is_unhealthy_with_503_when_Redis_is_unreachable_and_does_not_say_why()
    {
        await using var factory = await StartAsync(redis: "127.0.0.1:1,connectTimeout=500,abortConnect=false");
        var response = await GetAsync(factory, "/health/ready", Public);
        Assert.Equal(HttpStatusCode.ServiceUnavailable, response.StatusCode);
        await AssertOnlyStatusAsync(response, "Unhealthy");
    }

    [Fact]
    public async Task The_management_port_tells_what_each_check_found()
    {
        await using var factory = await StartAsync(redis: "127.0.0.1:1,connectTimeout=500,abortConnect=false");
        var response = await GetAsync(factory, "/health/details", Management);
        Assert.Equal(HttpStatusCode.ServiceUnavailable, response.StatusCode);
        var body = await BodyAsync(response);
        Assert.Equal("Unhealthy", body.GetProperty("status").GetString());
        var checks = body.GetProperty("checks").EnumerateArray().ToDictionary(
            c => c.GetProperty("name").GetString()!, c => (c.GetProperty("status").GetString(), c.GetProperty("description").GetString()));
        Assert.Equal(("Healthy", "PostgreSQL reachable"), checks["postgres"]);
        Assert.Equal(("Unhealthy", "Redis unreachable"), checks["redis"]);
        Assert.Equal(("Degraded", "No worker has reported"), checks["worker"]);
    }

    [Theory]
    [InlineData("/health/details")]
    [InlineData("/metrics")]
    public async Task Operator_endpoints_are_not_on_the_public_port(string path)
    {
        await using var factory = await StartAsync();
        Assert.Equal(HttpStatusCode.NotFound, (await GetAsync(factory, path, Public)).StatusCode);
    }

    [Fact]
    public async Task The_management_port_serves_nothing_of_the_public_api()
    {
        await using var factory = await StartAsync();
        Assert.Equal(HttpStatusCode.NotFound, (await GetAsync(factory, "/api/v1/auth/me", Management)).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await GetAsync(factory, "/health/ready", Management)).StatusCode);
    }

    [Fact]
    public async Task Without_a_management_port_there_are_no_operator_endpoints()
    {
        await using var factory = await StartAsync(managementPort: null);
        Assert.Equal(HttpStatusCode.NotFound, (await GetAsync(factory, "/health/details", Management)).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await GetAsync(factory, "/health/details", 0)).StatusCode);
    }
}
