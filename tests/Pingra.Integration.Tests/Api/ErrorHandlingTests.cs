using System.Net;
using System.Text.Json;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using Pingra.Api.Diagnostics;
using Pingra.Integration.Tests.Fixtures;

namespace Pingra.Integration.Tests.Api;

[Collection(ApiCollection.Name)]
public sealed class ErrorHandlingTests(ApiFixture fixture)
{
    private const string ThrowPath = "/__test/throw";
    private const string SecretMessage = "internal detail that must not leak";

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task Unknown_route_returns_problem_details_with_stable_code()
    {
        await using var factory = await fixture.CreateFactoryAsync();
        using var client = factory.CreateClient();

        var response = await client.GetAsync("/does-not-exist", Ct);

        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
        Assert.Equal("application/problem+json", response.Content.Headers.ContentType?.MediaType);
        using var problem = JsonDocument.Parse(await response.Content.ReadAsStringAsync(Ct));
        Assert.Equal(404, problem.RootElement.GetProperty("status").GetInt32());
        Assert.Equal("not_found", problem.RootElement.GetProperty("code").GetString());
        Assert.Equal(
            response.Headers.GetValues(CorrelationIdMiddleware.HeaderName).Single(),
            problem.RootElement.GetProperty("correlationId").GetString());
    }

    [Fact]
    public async Task Unhandled_exception_in_Production_returns_500_problem_details_without_internals()
    {
        await using var factory = await fixture.CreateFactoryAsync("Production", configureServices: AddThrowingEndpoint);
        using var client = factory.CreateClient();

        var response = await client.GetAsync(ThrowPath, Ct);

        Assert.Equal(HttpStatusCode.InternalServerError, response.StatusCode);
        Assert.Equal("application/problem+json", response.Content.Headers.ContentType?.MediaType);
        var body = await response.Content.ReadAsStringAsync(Ct);
        Assert.DoesNotContain(SecretMessage, body, StringComparison.Ordinal);
        using var problem = JsonDocument.Parse(body);
        Assert.Equal("internal_error", problem.RootElement.GetProperty("code").GetString());
    }

    [Theory]
    [InlineData(400, "bad_request")]
    [InlineData(404, "not_found")]
    [InlineData(409, "conflict")]
    [InlineData(429, "rate_limited")]
    [InlineData(500, "internal_error")]
    [InlineData(502, "internal_error")]
    [InlineData(418, "error")]
    public void Problem_codes_are_stable(int status, string expected)
    {
        Assert.Equal(expected, ProblemCodes.FromStatus(status));
    }

    /// <summary>Appends a throwing middleware after the app pipeline, inside its exception handler.</summary>
    private static void AddThrowingEndpoint(IServiceCollection services) =>
        services.AddSingleton<IStartupFilter>(new ThrowingStartupFilter());

    private sealed class ThrowingStartupFilter : IStartupFilter
    {
        public Action<IApplicationBuilder> Configure(Action<IApplicationBuilder> next) => app =>
        {
            next(app);
            app.Map(ThrowPath, branch => branch.Run(_ => throw new InvalidOperationException(SecretMessage)));
        };
    }
}
