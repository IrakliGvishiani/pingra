using System.Net;
using System.Net.Http.Json;
using Pingra.Integration.Tests.Fixtures;

namespace Pingra.Integration.Tests.Security;

/// <summary>
/// The API never answers for other origins (ADR 0021): the web client comes from the same origin, programs do not need CORS. A
/// page elsewhere can therefore neither read answers nor use the refresh cookie for a request whose answer it can read.
/// </summary>
[Collection(ApiCollection.Name)]
public sealed class CrossOriginTests(ApiFixture fixture) : IAsyncDisposable
{
    private const string Evil = "https://evil.example";

    private PingraApiFactory? _factory;

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    public async ValueTask DisposeAsync()
    {
        if (_factory is not null)
        {
            await _factory.DisposeAsync();
        }
    }

    public static TheoryData<string, string> Endpoints() => new()
    {
        { "POST", "/api/v1/auth/login" },
        { "POST", "/api/v1/auth/refresh" },
        { "POST", "/api/v1/auth/logout" },
        { "GET", "/api/v1/auth/me" },
        { "GET", "/api/v1/organizations" },
        { "DELETE", "/api/v1/organizations/00000000-0000-0000-0000-000000000001" },
        { "GET", "/api/v1/public/status/some-page" },
    };

    [Theory]
    [MemberData(nameof(Endpoints))]
    public async Task No_endpoint_allows_another_origin(string method, string path)
    {
        _factory = await fixture.CreateFactoryAsync(applyMigrations: true);
        using var client = _factory.CreateClient();

        using var preflight = new HttpRequestMessage(HttpMethod.Options, path);
        preflight.Headers.Add("Origin", Evil);
        preflight.Headers.Add("Access-Control-Request-Method", method);
        preflight.Headers.Add("Access-Control-Request-Headers", "authorization, content-type");
        using var answer = await client.SendAsync(preflight, Ct);
        AssertNoCors(answer);

        using var request = new HttpRequestMessage(new HttpMethod(method), path);
        request.Headers.Add("Origin", Evil);
        request.Headers.Add("Cookie", "pingra_rt=whatever");
        if (method is "POST")
        {
            request.Content = JsonContent.Create(new { email = "a@example.com", password = "x" });
        }

        using var response = await client.SendAsync(request, Ct);
        AssertNoCors(response);
        Assert.NotEqual(HttpStatusCode.InternalServerError, response.StatusCode);
    }

    private static void AssertNoCors(HttpResponseMessage response)
    {
        foreach (var header in new[] { "Access-Control-Allow-Origin", "Access-Control-Allow-Credentials", "Access-Control-Allow-Methods", "Access-Control-Allow-Headers" })
        {
            Assert.False(response.Headers.Contains(header), $"{header} on {response.RequestMessage?.Method} {response.RequestMessage?.RequestUri}");
        }
    }
}
