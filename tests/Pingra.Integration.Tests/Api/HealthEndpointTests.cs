using System.Net;
using System.Net.Http.Json;
using Pingra.Api.Health;
using Pingra.Integration.Tests.Fixtures;

namespace Pingra.Integration.Tests.Api;

[Collection(ApiCollection.Name)]
public sealed class HealthEndpointTests(ApiFixture fixture)
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task Live_is_healthy_without_checking_dependencies()
    {
        await using var factory = await fixture.CreateFactoryAsync();
        using var client = factory.CreateClient();

        var response = await client.GetAsync("/health/live", Ct);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var body = await response.Content.ReadFromJsonAsync<HealthResponse>(Ct);
        Assert.Equal("Healthy", body!.Status);
        Assert.Empty(body.Checks);
    }

    [Fact]
    public async Task Ready_is_healthy_when_PostgreSQL_and_Redis_are_reachable()
    {
        await using var factory = await fixture.CreateFactoryAsync();
        using var client = factory.CreateClient();

        var response = await client.GetAsync("/health/ready", Ct);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var body = await response.Content.ReadFromJsonAsync<HealthResponse>(Ct);
        Assert.Equal("Healthy", body!.Status);
        Assert.Equal(["postgres", "redis"], body.Checks.Select(c => c.Name).Order());
        Assert.All(body.Checks, c => Assert.Equal("Healthy", c.Status));
    }

    [Fact]
    public async Task Ready_is_unhealthy_with_503_when_Redis_is_unreachable()
    {
        await using var factory = await fixture.CreateFactoryAsync(
            redisConnectionString: "127.0.0.1:1,connectTimeout=500,abortConnect=false");
        using var client = factory.CreateClient();

        var response = await client.GetAsync("/health/ready", Ct);

        Assert.Equal(HttpStatusCode.ServiceUnavailable, response.StatusCode);
        var body = await response.Content.ReadFromJsonAsync<HealthResponse>(Ct);
        Assert.Equal("Unhealthy", body!.Status);
        Assert.Equal("Healthy", body.Checks.Single(c => c.Name == "postgres").Status);
        var redis = body.Checks.Single(c => c.Name == "redis");
        Assert.Equal("Unhealthy", redis.Status);
        Assert.Equal("Redis unreachable", redis.Description);
    }
}
