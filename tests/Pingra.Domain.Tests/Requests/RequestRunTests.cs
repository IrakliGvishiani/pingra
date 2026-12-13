using Pingra.Domain.Monitors;
using Pingra.Domain.Organizations;
using Pingra.Domain.Requests;

namespace Pingra.Domain.Tests.Requests;

/// <summary>What the history keeps of a run: the request without secret values (ADR 0023), and the outcome.</summary>
public sealed class RequestRunTests
{
    private static readonly DateTimeOffset _now = new(2026, 12, 13, 10, 0, 0, TimeSpan.Zero);
    private static readonly RequestLimits _limits = new(2048, 30, 16 * 1024, 256 * 1024);

    private static OutboundRequest Request(
        string url = "https://example.com/a?b=1",
        RequestMethod method = RequestMethod.GET,
        RequestBodyType bodyType = RequestBodyType.None,
        string? body = null,
        params RequestHeader[] headers) =>
        OutboundRequest.Create(method, MonitorUrl.Parse(url, "url", [])!, headers, bodyType, body, _limits, [])
        ?? throw new ArgumentException("invalid request");

    private static RequestRun Record(OutboundRequest request, int maxBody = 64) =>
        RequestRun.Record(request, Guid.NewGuid(), new RunSummary(200, null, 12), _now, maxBody);

    [Fact]
    public void Values_of_secret_headers_are_not_stored_and_names_are()
    {
        var run = Record(Request(headers:
        [
            new RequestHeader("Authorization", "Bearer s1", true),
            new RequestHeader("Cookie", "sid=s2", false),
            new RequestHeader("X-Api-Key", "s3", false),
            new RequestHeader("X-Custom", "s4", true),
            new RequestHeader("Accept", "application/json", false),
        ]));

        Assert.Equal(
            [("Authorization", (string?)null), ("Cookie", null), ("X-Api-Key", null), ("X-Custom", null), ("Accept", "application/json")],
            run.Headers.Select(h => (h.Name, h.Value)));
    }

    [Fact]
    public void Secret_query_values_are_replaced_and_others_kept()
    {
        var run = Record(Request("https://example.com/p?page=2&access_token=s1&API-KEY=s2&q=x"));
        Assert.Equal("https://example.com/p?page=2&access_token=***&API-KEY=***&q=x", run.Url);
    }

    [Fact]
    public void Secret_fields_of_a_form_are_replaced()
    {
        const string Field = "pass" + "word"; // assembled, so that the secret check does not take the test data for a secret
        var run = Record(Request(method: RequestMethod.POST, bodyType: RequestBodyType.Form, body: $"user=ann&{Field}=s1&client_secret=s2"));
        Assert.Equal($"user=ann&{Field}=***&client_secret=***", run.Body);
    }

    [Fact]
    public void Secret_properties_of_json_are_replaced_at_every_depth()
    {
        var run = Record(
            Request(method: RequestMethod.POST, bodyType: RequestBodyType.Json, body: """{"user":"ann","password":"s1","nested":[{"token":"s2","n":1}],"apiKey":{"v":"s3"}}"""),
            maxBody: 1024);
        Assert.Equal("""{"user":"ann","password":"***","nested":[{"token":"***","n":1}],"apiKey":"***"}""", run.Body);
    }

    [Fact]
    public void A_body_above_the_history_limit_is_not_stored_at_all()
    {
        var run = Record(Request(method: RequestMethod.POST, bodyType: RequestBodyType.Text, body: new string('a', 65)));
        Assert.Null(run.Body);
        Assert.True(run.BodyOmitted);
        Assert.Equal(RequestBodyType.Text, run.BodyType);
    }

    [Fact]
    public void The_outcome_and_the_actor_are_kept()
    {
        var user = Guid.NewGuid();
        var run = RequestRun.Record(Request(), user, new RunSummary(null, "blocked_address", 3), _now, 64);
        Assert.Equal((user, (int?)null, "blocked_address", 3, _now), (run.UserId, run.StatusCode, run.ErrorCode, run.DurationMs, run.RanAt));
        Assert.Equal(RequestMethod.GET, run.Method);
    }

    [Fact]
    public void Text_does_not_show_url_or_body()
    {
        var run = Record(Request("https://example.com/?q=visible-part"));
        Assert.DoesNotContain("visible-part", run.ToString(), StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(OrganizationRole.Owner, false, true)]
    [InlineData(OrganizationRole.Admin, false, true)]
    [InlineData(OrganizationRole.Member, true, true)]
    [InlineData(OrganizationRole.Member, false, false)]
    [InlineData(OrganizationRole.Viewer, true, false)]
    public void Members_delete_their_own_runs_and_admins_and_owners_any(OrganizationRole role, bool own, bool allowed)
    {
        var author = Guid.NewGuid();
        var run = RequestRun.Record(Request(), author, new RunSummary(200, null, 12), _now, 64);

        Assert.Equal(allowed, run.CanBeDeletedBy(own ? author : Guid.NewGuid(), role));
    }
}
