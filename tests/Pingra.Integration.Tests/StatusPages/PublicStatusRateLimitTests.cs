using System.Net;
using System.Net.Http.Json;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using Pingra.Integration.Tests.Fixtures;

namespace Pingra.Integration.Tests.StatusPages;

/// <summary>A host of its own with a small limit. A test header stands for the address of the client.</summary>
[Collection(ApiCollection.Name)]
public sealed class PublicStatusRateLimitTests(ApiFixture fixture)
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private sealed class TestClientAddress : IStartupFilter
    {
        public Action<IApplicationBuilder> Configure(Action<IApplicationBuilder> next) => app =>
        {
            app.Use((context, nextMiddleware) =>
            {
                if (context.Request.Headers.TryGetValue("X-Test-Client", out var address))
                {
                    context.Connection.RemoteIpAddress = IPAddress.Parse(address.ToString());
                }

                return nextMiddleware(context);
            });
            next(app);
        };
    }

    private static async Task<HttpResponseMessage> VisitAsync(HttpClient client, string address)
    {
        using var request = new HttpRequestMessage(HttpMethod.Get, "/api/v1/public/status/no-such-page");
        request.Headers.Add("X-Test-Client", address);
        return await client.SendAsync(request, Ct);
    }

    [Fact]
    public async Task Each_client_address_has_its_own_limit_and_other_endpoints_are_not_limited()
    {
        await using var factory = await fixture.CreateFactoryAsync(
            applyMigrations: true,
            settings: new() { ["PublicStatus:RequestsPerMinute"] = "3" },
            configureServices: services => services.AddSingleton<IStartupFilter, TestClientAddress>());
        using var client = factory.CreateClient();

        for (var i = 0; i < 3; i++)
        {
            Assert.Equal(HttpStatusCode.NotFound, (await VisitAsync(client, "198.51.100.1")).StatusCode);
        }

        using var limited = await VisitAsync(client, "198.51.100.1");
        Assert.Equal(HttpStatusCode.TooManyRequests, limited.StatusCode);
        Assert.True(limited.Headers.RetryAfter?.Delta is { } wait && wait > TimeSpan.Zero, limited.Headers.RetryAfter?.ToString());
        var problem = await limited.Content.ReadFromJsonAsync<Dictionary<string, object>>(Ct);
        Assert.Equal("rate_limited", problem!["code"].ToString());
        Assert.False(limited.Headers.Contains("Set-Cookie"));

        // Another visitor is not affected, and neither is the rest of the API.
        Assert.Equal(HttpStatusCode.NotFound, (await VisitAsync(client, "198.51.100.2")).StatusCode);
        using var health = new HttpRequestMessage(HttpMethod.Get, "/health/live");
        health.Headers.Add("X-Test-Client", "198.51.100.1");
        Assert.Equal(HttpStatusCode.OK, (await client.SendAsync(health, Ct)).StatusCode);
    }
}
