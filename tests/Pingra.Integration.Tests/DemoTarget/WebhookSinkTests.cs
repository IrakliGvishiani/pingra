using System.Net;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Pingra.DemoTarget;
using Pingra.Integration.Tests.Alerts;

namespace Pingra.Integration.Tests.DemoTarget;

public sealed class WebhookSinkTests : IAsyncDisposable
{
    private const string Secret = "change_me_sink";
    private const string Body = "{\"event\": \"Opened\"}";

    private readonly WebApplicationFactory<DemoTargetAssembly> _factory =
        new WebApplicationFactory<DemoTargetAssembly>().WithWebHostBuilder(b => b.UseSetting("Sink:Secret", Secret));

    private readonly HttpClient _client;

    public WebhookSinkTests() => _client = _factory.CreateClient();

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    public async ValueTask DisposeAsync()
    {
        _client.Dispose();
        await _factory.DisposeAsync();
    }

    private static string Time(int secondsAgo = 0) =>
        DateTimeOffset.UtcNow.AddSeconds(-secondsAgo).ToUnixTimeSeconds().ToString(System.Globalization.CultureInfo.InvariantCulture);

    private static Task<HttpStatusCode> PostAsync(HttpClient client, string? signature, string body = Body, string id = "d-1") => Send(client, signature, body, id);

    private static async Task<HttpStatusCode> Send(HttpClient client, string? signature, string body, string id)
    {
        using var request = new HttpRequestMessage(HttpMethod.Post, "/webhook-sink");
        request.Content = new ByteArrayContent(Encoding.UTF8.GetBytes(body));
        request.Content.Headers.ContentType = new MediaTypeHeaderValue("application/json");
        request.Headers.Add("X-Pingra-Delivery", id);
        request.Headers.Add("X-Pingra-Event", "Opened");
        if (signature is not null)
        {
            request.Headers.TryAddWithoutValidation("X-Pingra-Signature", signature);
        }

        return (await client.SendAsync(request, Ct)).StatusCode;
    }

    private static string Sign(string body = Body, int secondsAgo = 0, string secret = Secret) => WebhookLab.Sign(secret, Time(secondsAgo), body);

    private static async Task<JsonElement> ReadAsync(HttpClient client) =>
        JsonDocument.Parse(await client.GetStringAsync("/webhook-sink", Ct)).RootElement;

    [Fact]
    public async Task A_valid_message_is_recorded()
    {
        Assert.Equal(HttpStatusCode.NoContent, await PostAsync(_client, Sign()));
        var state = await ReadAsync(_client);
        var delivery = Assert.Single(state.GetProperty("deliveries").EnumerateArray());
        Assert.Equal(("d-1", "Opened", true, 204), (delivery.GetProperty("deliveryId").GetString(), delivery.GetProperty("event").GetString(), delivery.GetProperty("signatureValid").GetBoolean(), delivery.GetProperty("answeredWith").GetInt32()));
        Assert.Equal("Opened", delivery.GetProperty("body").GetProperty("event").GetString());
        Assert.Equal(JsonValueKind.Null, delivery.GetProperty("signatureProblem").ValueKind);
        Assert.DoesNotContain(Secret, state.GetRawText(), StringComparison.Ordinal);
    }

    public static TheoryData<string, string> Invalid() => new()
    {
        { "missing", "malformed" }, { "t=1", "malformed" }, { "v1=aa", "malformed" }, { "t=x,v1=aa", "malformed" },
        { "other-secret", "wrong" }, { "other-body", "wrong" }, { "old", "too_old_or_too_new" }, { "new", "too_old_or_too_new" },
    };

    [Theory]
    [MemberData(nameof(Invalid))]
    public async Task An_invalid_signature_is_refused_and_recorded(string kind, string problem)
    {
        var signature = kind switch
        {
            "missing" => null,
            "other-secret" => Sign(secret: "change_me_other"),
            "other-body" => Sign("{}"),
            "old" => Sign(secondsAgo: 310),
            "new" => Sign(secondsAgo: -310),
            _ => kind,
        };
        Assert.Equal(HttpStatusCode.Unauthorized, await PostAsync(_client, signature));
        var delivery = Assert.Single((await ReadAsync(_client)).GetProperty("deliveries").EnumerateArray());
        Assert.Equal((false, problem, 401), (delivery.GetProperty("signatureValid").GetBoolean(), delivery.GetProperty("signatureProblem").GetString(), delivery.GetProperty("answeredWith").GetInt32()));
    }

    [Theory]
    [InlineData(290)]
    [InlineData(-290)]
    public async Task Five_minutes_are_tolerated(int secondsAgo) =>
        Assert.Equal(HttpStatusCode.NoContent, await PostAsync(_client, Sign(secondsAgo: secondsAgo)));

    [Fact]
    public async Task It_uses_the_shared_vectors()
    {
        var root = new DirectoryInfo(AppContext.BaseDirectory);
        while (!File.Exists(Path.Combine(root.FullName, "Pingra.sln")))
        {
            root = root.Parent!;
        }

        using var vectors = JsonDocument.Parse(await File.ReadAllTextAsync(Path.Combine(root.FullName, "tests", "shared", "webhook-signatures.json"), Ct));
        Assert.Equal(7, vectors.RootElement.GetArrayLength());
        Assert.All(vectors.RootElement.EnumerateArray(), v => Assert.Null(WebhookSink.FindProblem(
            v.GetProperty("secret").GetString(),
            v.GetProperty("signature").GetString(),
            Encoding.UTF8.GetBytes(v.GetProperty("body").GetString()!),
            DateTimeOffset.FromUnixTimeSeconds(v.GetProperty("timestamp").GetInt64()))));
    }

    [Fact]
    public async Task It_can_be_told_to_fail_and_goes_on_afterwards()
    {
        Assert.Equal(HttpStatusCode.OK, (await _client.PostAsync("/control/sink-fail?count=2", null, Ct)).StatusCode);
        Assert.Equal(2, (await ReadAsync(_client)).GetProperty("remainingFailures").GetInt32());
        var answers = new List<HttpStatusCode>();
        for (var i = 0; i < 3; i++)
        {
            answers.Add(await PostAsync(_client, Sign()));
        }

        Assert.Equal([HttpStatusCode.InternalServerError, HttpStatusCode.InternalServerError, HttpStatusCode.NoContent], answers);
        Assert.Equal([204, 500, 500], (await ReadAsync(_client)).GetProperty("deliveries").EnumerateArray().Select(d => d.GetProperty("answeredWith").GetInt32()));
        Assert.Equal(0, (await ReadAsync(_client)).GetProperty("remainingFailures").GetInt32());
    }

    [Fact]
    public async Task Failing_can_be_ended()
    {
        await _client.PostAsync("/control/sink-fail?count=5", null, Ct);
        await _client.PostAsync("/control/sink-fail?count=0", null, Ct);
        Assert.Equal(HttpStatusCode.NoContent, await PostAsync(_client, Sign()));
    }

    [Theory]
    [InlineData("")]
    [InlineData("?count=-1")]
    [InlineData("?count=1001")]
    [InlineData("?count=x")]
    public async Task A_wrong_count_is_refused(string query) =>
        Assert.Equal(HttpStatusCode.BadRequest, (await _client.PostAsync($"/control/sink-fail{query}", null, Ct)).StatusCode);

    [Fact]
    public async Task The_newest_fifty_are_kept()
    {
        for (var i = 0; i < 53; i++)
        {
            await PostAsync(_client, Sign(), id: $"d-{i}");
        }

        var ids = (await ReadAsync(_client)).GetProperty("deliveries").EnumerateArray().Select(d => d.GetProperty("deliveryId").GetString()).ToList();
        Assert.Equal((50, "d-52", "d-3"), (ids.Count, ids[0], ids[^1]));
    }

    [Fact]
    public async Task A_body_that_is_not_json_is_recorded_without_it()
    {
        await PostAsync(_client, Sign("not json"), "not json");
        Assert.Equal(JsonValueKind.Null, (await ReadAsync(_client)).GetProperty("deliveries")[0].GetProperty("body").ValueKind);
    }

    [Fact]
    public async Task A_large_body_is_refused()
    {
        var body = new string('a', WebhookSink.MaxBodyBytes + 1);
        Assert.Equal(HttpStatusCode.RequestEntityTooLarge, await PostAsync(_client, Sign(body), body));
        Assert.Empty((await ReadAsync(_client)).GetProperty("deliveries").EnumerateArray());
    }

    [Fact]
    public async Task Without_a_secret_nothing_is_valid()
    {
        await using var factory = new WebApplicationFactory<DemoTargetAssembly>();
        using var client = factory.CreateClient();
        Assert.Equal(HttpStatusCode.Unauthorized, await PostAsync(client, Sign()));
        Assert.Equal("no_secret_configured", (await ReadAsync(client)).GetProperty("deliveries")[0].GetProperty("signatureProblem").GetString());
    }

    [Fact]
    public async Task The_switch_for_checks_does_not_affect_it()
    {
        await _client.PostAsync("/control/fail", null, Ct);
        Assert.Equal(HttpStatusCode.NoContent, await PostAsync(_client, Sign()));
    }
}
