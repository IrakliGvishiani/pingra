using System.Net;
using Microsoft.AspNetCore.Mvc.Testing;
using Pingra.DemoTarget;

namespace Pingra.Integration.Tests.DemoTarget;

public sealed class DemoTargetTests : IAsyncDisposable
{
    private readonly WebApplicationFactory<DemoTargetAssembly> _factory = new();
    private readonly HttpClient _client;

    public DemoTargetTests() => _client = _factory.CreateClient();

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    public async ValueTask DisposeAsync()
    {
        _client.Dispose();
        await _factory.DisposeAsync();
    }

    [Theory]
    [InlineData("/ok")]
    [InlineData("/health")]
    public async Task Target_endpoints_succeed_by_default(string path)
    {
        var response = await _client.GetAsync(path, Ct);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
    }

    [Theory]
    [InlineData(200)]
    [InlineData(204)]
    [InlineData(404)]
    [InlineData(500)]
    [InlineData(503)]
    public async Task Status_returns_the_requested_code(int code)
    {
        var response = await _client.GetAsync($"/status/{code}", Ct);
        Assert.Equal(code, (int)response.StatusCode);
    }

    [Theory]
    [InlineData("/status/99")]
    [InlineData("/status/600")]
    [InlineData("/slow?ms=-1")]
    [InlineData("/slow?ms=30001")]
    [InlineData("/flaky?rate=1.5")]
    [InlineData("/flaky?rate=-0.1")]
    public async Task Invalid_parameters_return_400(string path)
    {
        var response = await _client.GetAsync(path, Ct);
        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
    }

    [Fact]
    public async Task Slow_waits_at_least_the_requested_time()
    {
        var started = TimeProvider.System.GetTimestamp();
        var response = await _client.GetAsync("/slow?ms=200", Ct);
        var elapsed = TimeProvider.System.GetElapsedTime(started);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.True(elapsed >= TimeSpan.FromMilliseconds(190), $"elapsed {elapsed.TotalMilliseconds} ms");
    }

    [Theory]
    [InlineData(0.0, HttpStatusCode.OK)]
    [InlineData(1.0, HttpStatusCode.InternalServerError)]
    public async Task Flaky_with_extreme_rates_is_deterministic(double rate, HttpStatusCode expected)
    {
        for (var i = 0; i < 10; i++)
        {
            var response = await _client.GetAsync($"/flaky?rate={rate.ToString(System.Globalization.CultureInfo.InvariantCulture)}", Ct);
            Assert.Equal(expected, response.StatusCode);
        }
    }

    [Fact]
    public async Task Fail_switches_target_endpoints_to_503_and_recover_switches_back()
    {
        (await _client.PostAsync("/control/fail", null, Ct)).EnsureSuccessStatusCode();

        Assert.Equal(HttpStatusCode.ServiceUnavailable, (await _client.GetAsync("/health", Ct)).StatusCode);
        Assert.Equal(HttpStatusCode.ServiceUnavailable, (await _client.GetAsync("/ok", Ct)).StatusCode);
        Assert.Contains("true", await _client.GetStringAsync("/control/state", Ct), StringComparison.Ordinal);

        (await _client.PostAsync("/control/recover", null, Ct)).EnsureSuccessStatusCode();

        Assert.Equal(HttpStatusCode.OK, (await _client.GetAsync("/health", Ct)).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await _client.GetAsync("/ok", Ct)).StatusCode);
        Assert.Contains("false", await _client.GetStringAsync("/control/state", Ct), StringComparison.Ordinal);
    }

    [Fact]
    public async Task Control_endpoints_require_POST_to_change_state()
    {
        var response = await _client.GetAsync("/control/fail", Ct);
        Assert.Equal(HttpStatusCode.MethodNotAllowed, response.StatusCode);
    }
}
