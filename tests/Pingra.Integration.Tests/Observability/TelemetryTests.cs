using System.Net;
using Microsoft.AspNetCore.Hosting;
using Microsoft.Extensions.DependencyInjection;
using OpenTelemetry.Trace;
using Pingra.Integration.Tests.Fixtures;

namespace Pingra.Integration.Tests.Observability;

/// <summary>
/// Metrics are scraped by Prometheus on the management port; traces and metrics go out over OTLP only when an endpoint is
/// configured (C2).
/// </summary>
[Collection(ApiCollection.Name)]
public sealed class TelemetryTests(ApiFixture fixture)
{
    private const int Management = 8081;

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private Task<PingraApiFactory> StartAsync(Dictionary<string, string?>? settings = null)
    {
        var all = new Dictionary<string, string?> { ["Management:Port"] = "8081" };
        foreach (var (key, value) in settings ?? [])
        {
            all[key] = value;
        }

        return fixture.CreateFactoryAsync(settings: all, configureServices: s => s.AddSingleton<IStartupFilter, TestLocalPort>());
    }

    private static async Task<HttpResponseMessage> SendAsync(PingraApiFactory factory, string path, int port, string? apiKey = null)
    {
        using var client = factory.CreateClient();
        using var request = new HttpRequestMessage(HttpMethod.Get, path);
        request.Headers.Add(TestLocalPort.Header, port.ToString(System.Globalization.CultureInfo.InvariantCulture));
        if (apiKey is not null)
        {
            request.Headers.Add("X-Api-Key", apiKey);
        }

        return await client.SendAsync(request, Ct);
    }

    [Fact]
    public async Task Prometheus_scrapes_the_metrics_of_the_api_on_the_management_port()
    {
        await using var factory = await StartAsync();
        Assert.Equal(HttpStatusCode.Unauthorized, (await SendAsync(factory, $"/api/v1/organizations/{Guid.NewGuid()}/monitors", 8080, apiKey: "pgr_nothing")).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await SendAsync(factory, "/api/v1/auth/me", 8080, apiKey: "pgr_nothing")).StatusCode);

        var scrape = await SendAsync(factory, "/metrics", Management);
        var text = await scrape.Content.ReadAsStringAsync(Ct);

        Assert.Equal(HttpStatusCode.OK, scrape.StatusCode);
        Assert.Equal("text/plain", scrape.Content.Headers.ContentType?.MediaType);
        Assert.Matches("""pingra_api_keys_authentications_total\{[^}]*outcome="invalid"[^}]*\} 1""", text);
        Assert.Matches("""pingra_api_keys_authentications_total\{[^}]*outcome="not_accepted"[^}]*\} 1""", text);
        Assert.Contains("http_server_request_duration_seconds", text, StringComparison.Ordinal);
        Assert.DoesNotContain("pgr_nothing", text, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Without_an_otlp_endpoint_nothing_is_traced()
    {
        await using var factory = await StartAsync();
        Assert.Null(factory.Services.GetService<TracerProvider>());
    }

    [Fact]
    public async Task With_an_otlp_endpoint_requests_are_traced()
    {
        // A host setting, like an environment variable: the hosts decide while they register their services.
        await using var factory = await StartAsync();
        await using var traced = factory.WithWebHostBuilder(builder => builder.UseSetting("Telemetry:OtlpEndpoint", "http://127.0.0.1:4317"));
        Assert.NotNull(traced.Services.GetService<TracerProvider>());
    }
}
