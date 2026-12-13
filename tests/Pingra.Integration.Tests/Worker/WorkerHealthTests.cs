using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Time.Testing;
using Pingra.Infrastructure.Persistence;
using Pingra.Integration.Tests.Fixtures;
using Pingra.Worker;

namespace Pingra.Integration.Tests.Worker;

/// <summary>The Worker answers health requests on its management port, and only there (C1). Its loops do not run here.</summary>
[Collection(ApiCollection.Name)]
public sealed class WorkerHealthTests(ApiFixture fixture)
{
    private const int Management = 8081;

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private sealed class WorkerFactory(string database, string redis, TimeProvider time) : WebApplicationFactory<WorkerAssembly>
    {
        protected override void ConfigureWebHost(IWebHostBuilder builder)
        {
            builder.UseEnvironment("Development");
            builder.ConfigureAppConfiguration((_, config) => config.AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["Database:ConnectionString"] = PostgresFixture.AppConnectionString(database),
                ["Database:MigrationConnectionString"] = database,
                ["Redis:ConnectionString"] = redis,
                ["Email:Host"] = "mail.invalid",
                ["Email:FromAddress"] = "no-reply@pingra.localhost",
                ["Management:Port"] = Management.ToString(System.Globalization.CultureInfo.InvariantCulture),
            }));
            builder.ConfigureServices(services =>
            {
                // The loops of the Worker stay off; the web host itself stays.
                foreach (var loop in services.Where(d => d.ServiceType == typeof(IHostedService)
                    && d.ImplementationType?.Namespace?.StartsWith("Pingra", StringComparison.Ordinal) == true).ToList())
                {
                    services.Remove(loop);
                }

                services.RemoveAll<TimeProvider>();
                services.AddSingleton(time);
                services.AddSingleton<IStartupFilter, TestLocalPort>();
            });
        }
    }

    private static async Task<HttpResponseMessage> GetAsync(WorkerFactory factory, string path, int port = Management)
    {
        using var client = factory.CreateClient();
        using var request = new HttpRequestMessage(HttpMethod.Get, path);
        request.Headers.Add(TestLocalPort.Header, port.ToString(System.Globalization.CultureInfo.InvariantCulture));
        return await client.SendAsync(request, Ct);
    }

    private static async Task<string?> StatusAsync(HttpResponseMessage response) =>
        (await response.Content.ReadFromJsonAsync<JsonElement>(Ct)).GetProperty("status").GetString();

    [Fact]
    public async Task The_worker_is_ready_once_its_heartbeat_reaches_the_database()
    {
        var time = new FakeTimeProvider(new DateTimeOffset(2026, 12, 7, 10, 0, 0, TimeSpan.Zero));
        await using var factory = new WorkerFactory(await fixture.Postgres.NewTestDatabaseAsync(Ct), fixture.RedisConnectionString, time);
        await factory.Services.MigratePingraDatabaseAsync(Ct);

        var live = await GetAsync(factory, "/health/live");
        Assert.Equal((HttpStatusCode.OK, "Healthy"), (live.StatusCode, await StatusAsync(live)));

        var before = await GetAsync(factory, "/health/ready");
        Assert.Equal((HttpStatusCode.ServiceUnavailable, "Unhealthy"), (before.StatusCode, await StatusAsync(before)));

        await factory.Services.GetRequiredService<HeartbeatRun>().ExecuteAsync(Ct);
        var after = await GetAsync(factory, "/health/ready");
        Assert.Equal((HttpStatusCode.OK, "Healthy"), (after.StatusCode, await StatusAsync(after)));

        var details = await (await GetAsync(factory, "/health/details")).Content.ReadFromJsonAsync<JsonElement>(Ct);
        Assert.Equal(
            ["heartbeat", "postgres", "redis"],
            details.GetProperty("checks").EnumerateArray().Select(c => c.GetProperty("name").GetString()).Order());
    }

    [Fact]
    public async Task Metrics_on_the_management_port_and_nothing_else()
    {
        await using var factory = new WorkerFactory(await fixture.Postgres.NewTestDatabaseAsync(Ct), fixture.RedisConnectionString, TimeProvider.System);
        Assert.Equal(HttpStatusCode.NotFound, (await GetAsync(factory, "/health/live", port: 5000)).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await GetAsync(factory, "/anything")).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await GetAsync(factory, "/metrics", port: 5000)).StatusCode);

        var metrics = await GetAsync(factory, "/metrics");
        Assert.Equal(HttpStatusCode.OK, metrics.StatusCode);
        Assert.Equal("text/plain", metrics.Content.Headers.ContentType?.MediaType);
    }
}
