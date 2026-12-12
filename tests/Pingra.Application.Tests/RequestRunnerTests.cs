using Pingra.Application.Common;
using Pingra.Application.Organizations;
using Pingra.Application.Requests;
using Pingra.Domain.ApiKeys;
using Pingra.Domain.Auditing;
using Pingra.Domain.Common;
using Pingra.Domain.Monitors;
using Pingra.Domain.Organizations;
using Pingra.Domain.Requests;

namespace Pingra.Application.Tests;

/// <summary>The use case of the request runner with fakes: what happens in which order, and what is refused before anything runs.</summary>
public sealed class RunHttpRequestTests
{
    private readonly RunnerWorld _world = new();

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static RunRequestInput Post() => new(
        "POST",
        "https://api.example.com/items?token=q-secret",
        [new NameValueInput("X-Api-Key", "h-secret"), new NameValueInput("Accept", "application/json")],
        Body: new RunBodyInput("json", """{"password":"b-secret"}"""),
        Auth: new RunAuthInput("bearer", Token: "a-secret"));

    [Fact]
    public async Task A_run_is_limited_then_sent_then_stored_trimmed_and_audited_without_secrets()
    {
        var response = await _world.Run().ExecuteAsync(Post(), Ct);

        Assert.Equal(["plan", "limit", "run", "begin", "add", "save", "trim 20", "commit"], _world.Steps);
        Assert.Equal(201, response.Result.StatusCode);
        var run = Assert.Single(_world.Runs);
        Assert.Equal(response.HistoryId, run.Id);
        var entry = Assert.Single(_world.Audit);
        Assert.Equal(("request.ran", "request_run", run.Id.ToString()), (entry.Action, entry.Entity, entry.EntityId));
        Assert.Equal("POST api.example.com 201 12 ms", entry.Details);
        Assert.Equal(["response"], _world.Outcomes);
        foreach (var secret in new[] { "q-secret", "h-secret", "b-secret", "a-secret" })
        {
            Assert.DoesNotContain(secret, run.Url + string.Join(' ', run.Headers.Select(h => h.Value)) + run.Body, StringComparison.Ordinal);
        }
    }

    [Fact]
    public async Task The_runner_gets_the_secrets_it_has_to_send()
    {
        await _world.Run().ExecuteAsync(Post(), Ct);

        var sent = Assert.Single(_world.Sent);
        Assert.Equal("https://api.example.com/items?token=q-secret", sent.Url.Value);
        Assert.Equal(
            [("X-Api-Key", "h-secret", false), ("Accept", "application/json", false), ("Authorization", "Bearer a-secret", true)],
            sent.Headers.Select(h => (h.Name, h.Value, h.IsSecret)));
        Assert.Equal((RequestBodyType.Json, """{"password":"b-secret"}"""), (sent.BodyType, sent.Body));
    }

    [Fact]
    public async Task A_failure_is_stored_with_its_code()
    {
        _world.Result = RunResult.Failed(RunErrorCodes.BlockedAddress, "The target address is not allowed.", 3, []);

        await _world.Run().ExecuteAsync(new RunRequestInput("GET", "http://10.0.0.1/"), Ct);

        Assert.Equal((null, "blocked_address"), (_world.Runs[0].StatusCode, _world.Runs[0].ErrorCode));
        Assert.Equal("GET 10.0.0.1 blocked_address 3 ms", _world.Audit[0].Details);
        Assert.Equal(["blocked_address"], _world.Outcomes);
    }

    [Fact]
    public async Task Invalid_input_takes_nothing_from_the_limit_and_sends_nothing()
    {
        var error = await Assert.ThrowsAsync<DomainException>(() => _world.Run().ExecuteAsync(new RunRequestInput("TRACE", "https://example.com/"), Ct));

        Assert.Equal(ErrorCodes.ValidationFailed, error.Code);
        Assert.Empty(_world.Steps);
        Assert.Equal(["invalid"], _world.Outcomes);
    }

    [Fact]
    public async Task A_refused_limit_sends_nothing_stores_nothing_and_says_when_to_retry()
    {
        _world.Limit = new RunLimitDecision(false, TimeSpan.FromSeconds(42));

        var error = await Assert.ThrowsAsync<DomainException>(() => _world.Run().ExecuteAsync(Post(), Ct));

        Assert.Equal((ErrorKind.TooManyRequests, "rate_limited"), (error.Kind, error.Code));
        Assert.Equal(42, error.Extensions["retryAfterSeconds"]);
        Assert.Equal(["plan", "limit"], _world.Steps);
        Assert.Empty(_world.Sent);
        Assert.Empty(_world.Runs);
        Assert.Empty(_world.Audit);
        Assert.Equal(["rate_limited"], _world.Outcomes);
    }

    [Fact]
    public async Task A_viewer_is_refused_before_anything_happens()
    {
        _world.Role = OrganizationRole.Viewer;
        var error = await Assert.ThrowsAsync<DomainException>(() => _world.Run().ExecuteAsync(Post(), Ct));
        Assert.Equal(ErrorKind.Forbidden, error.Kind);
        Assert.Empty(_world.Steps);
    }

    [Fact]
    public async Task An_api_key_is_refused_before_anything_happens_whatever_its_scopes()
    {
        _world.Caller = new ApiKeyCaller(Guid.NewGuid(), _world.OrganizationId, Enum.GetValues<ApiKeyScope>(), 600);
        var error = await Assert.ThrowsAsync<DomainException>(() => _world.Run().ExecuteAsync(Post(), Ct));
        Assert.Equal(ErrorKind.Forbidden, error.Kind);
        Assert.Empty(_world.Steps);
    }

    /// <summary>One organization on the Free plan with a member, a runner that answers 201, kept in memory.</summary>
    internal sealed class RunnerWorld :
        ICurrentTenant, ICurrentUser, ICurrentApiKey, ICurrentPlan, IRunLimiter, IRequestRunner, IRequestRuns, IUnitOfWork, IAuditLog, IRequestRunMetrics
    {
        public static readonly RequestRunnerLimits Limits = new(new RequestLimits(2048, 30, 16 * 1024, 256 * 1024), 50, 16 * 1024);

        private readonly ManualClock _clock = new();

        public Guid OrganizationId { get; } = Guid.CreateVersion7();

        public OrganizationRole Role { get; set; } = OrganizationRole.Member;

        public ApiKeyCaller? Caller { get; set; }

        public RunLimitDecision Limit { get; set; } = new(true, TimeSpan.Zero);

        public RunResult Result { get; set; } = new() { StatusCode = 201, Reason = "Created", Timings = new RunTimings(12, 10, 2) };

        public List<string> Steps { get; } = [];

        public List<OutboundRequest> Sent { get; } = [];

        public List<RequestRun> Runs { get; } = [];

        public List<AuditLogEntry> Audit { get; } = [];

        public List<string> Outcomes { get; } = [];

        public Guid? Id { get; } = Guid.CreateVersion7();

        public string? NormalizedEmail => null;

        Guid? ICurrentTenant.OrganizationId => OrganizationId;

        OrganizationRole? ICurrentTenant.Role => Role;

        public RunHttpRequest Run() => new(
            this, this, this, new RunRequestReader(Limits), this, this, this, this, this, new AuditTrail(this, this, this, _clock), this, Limits, _clock);

        void ICurrentTenant.Enter(Guid organizationId, OrganizationRole role) => throw new NotSupportedException();

        void ICurrentTenant.EnterAsSystem(Guid organizationId) => throw new NotSupportedException();

        Task<Plan> ICurrentPlan.GetAsync(CancellationToken ct)
        {
            Steps.Add("plan");
            return Task.FromResult(Plan.Seed.Single(p => p.Id == Plan.FreeId));
        }

        Task<RunLimitDecision> IRunLimiter.TakeAsync(Guid userId, Guid organizationId, Plan plan, CancellationToken ct)
        {
            Steps.Add("limit");
            Assert.Equal((Id, OrganizationId), (userId, organizationId));
            return Task.FromResult(Limit);
        }

        Task<RunResult> IRequestRunner.RunAsync(OutboundRequest request, CancellationToken ct)
        {
            Steps.Add("run");
            Sent.Add(request);
            return Task.FromResult(Result);
        }

        void IRequestRuns.Add(RequestRun run)
        {
            Steps.Add("add");
            Runs.Add(run);
        }

        void IRequestRuns.Remove(RequestRun run) => Runs.Remove(run);

        Task<RequestRun?> IRequestRuns.FindAsync(Guid id, CancellationToken ct) => Task.FromResult(Runs.Find(r => r.Id == id));

        Task<PagedResult<RequestRunListItemDto>> IRequestRuns.ListAsync(PageRequest page, CancellationToken ct) => throw new NotSupportedException();

        Task IRequestRuns.TrimAsync(int keep, CancellationToken ct)
        {
            Steps.Add($"trim {keep}");
            return Task.CompletedTask;
        }

        Task<int> IRequestRuns.RemoveAllAsync(CancellationToken ct) => throw new NotSupportedException();

        async Task<T> IUnitOfWork.InTransactionAsync<T>(Func<Task<T>> work, CancellationToken cancellationToken)
        {
            Steps.Add("begin");
            var result = await work();
            Steps.Add("commit");
            return result;
        }

        Task IUnitOfWork.SaveAsync(CancellationToken cancellationToken)
        {
            Steps.Add("save");
            return Task.CompletedTask;
        }

        void IAuditLog.Add(AuditLogEntry entry) => Audit.Add(entry);

        void IRequestRunMetrics.Ran(string outcome) => Outcomes.Add(outcome);
    }

    internal sealed class ManualClock : TimeProvider
    {
        public DateTimeOffset Now { get; set; } = new(2026, 12, 13, 10, 0, 0, TimeSpan.Zero);

        public override DateTimeOffset GetUtcNow() => Now;
    }
}

/// <summary>Reading the input of a run into a request: query, auth helpers, body types.</summary>
public sealed class RunRequestReaderTests
{
    private static readonly RunRequestReader _reader = new(RunHttpRequestTests.RunnerWorld.Limits);

    private static OutboundRequest Read(RunRequestInput input) => _reader.Read(input);

    private static void AssertField(RunRequestInput input, string field, string code)
    {
        var error = Assert.Throws<DomainException>(() => Read(input));
        Assert.Contains(error.Errors, e => e.Field == field && e.Code == code);
    }

    [Theory]
    [InlineData("GET")]
    [InlineData("POST")]
    [InlineData("PUT")]
    [InlineData("PATCH")]
    [InlineData("DELETE")]
    [InlineData("HEAD")]
    [InlineData("OPTIONS")]
    public void The_seven_methods_are_accepted(string method) => Assert.Equal(method, Read(new(method, "https://example.com/")).Method.ToString());

    [Theory]
    [InlineData("TRACE")]
    [InlineData("CONNECT")]
    [InlineData("get")]
    [InlineData("1")]
    [InlineData(null)]
    public void Other_methods_are_refused(string? method) => AssertField(new(method, "https://example.com/"), "method", ErrorCodes.InvalidValue);

    [Theory]
    [InlineData("ftp://example.com/", ErrorCodes.SchemeNotAllowed)]
    [InlineData("file:///etc/passwd", ErrorCodes.SchemeNotAllowed)]
    [InlineData("gopher://example.com/", ErrorCodes.SchemeNotAllowed)]
    [InlineData("https://user:pw@example.com/", ErrorCodes.CredentialsNotAllowed)]
    [InlineData("example.com", ErrorCodes.InvalidFormat)]
    [InlineData(null, ErrorCodes.Required)]
    public void Only_http_and_https_urls_without_credentials(string? url, string code) => AssertField(new("GET", url), "url", code);

    [Fact]
    public void Query_parameters_are_encoded_and_appended()
    {
        var request = Read(new("GET", "https://example.com/p?a=1", Query: [new("b c", "d&e"), new("f", null)]));
        Assert.Equal("https://example.com/p?a=1&b%20c=d%26e&f=", request.Url.Value);
        Assert.Equal("https://example.com/?x=1", Read(new("GET", "https://example.com/", Query: [new("x", "1")])).Url.Value);
    }

    [Fact]
    public void A_query_parameter_needs_a_name_and_there_is_a_limit()
    {
        AssertField(new("GET", "https://example.com/", Query: [new(null, "1")]), "query[0].name", ErrorCodes.Required);
        AssertField(new("GET", "https://example.com/", Query: [.. Enumerable.Range(0, 51).Select(i => new NameValueInput($"p{i}", "v"))]), "query", ErrorCodes.TooMany);
    }

    [Fact]
    public void Bearer_and_basic_become_a_secret_authorization_header()
    {
        Assert.Equal(
            ("Authorization", "Bearer t1", true),
            Read(new("GET", "https://example.com/", Auth: new("bearer", Token: "t1"))).Headers.Select(h => (h.Name, h.Value, h.IsSecret)).Single());
        Assert.Equal(
            "Basic " + Convert.ToBase64String("ann:pw:1"u8.ToArray()),
            Read(new("GET", "https://example.com/", Auth: new("basic", Username: "ann", Password: "pw:1"))).Headers.Single().Value);
    }

    [Fact]
    public void Auth_helpers_are_checked()
    {
        AssertField(new("GET", "https://example.com/", Auth: new("bearer")), "auth.token", ErrorCodes.Required);
        AssertField(new("GET", "https://example.com/", Auth: new("basic", Username: "a:b", Password: "c")), "auth.username", ErrorCodes.InvalidValue);
        AssertField(new("GET", "https://example.com/", Auth: new("digest")), "auth.type", ErrorCodes.InvalidValue);
        AssertField(
            new("GET", "https://example.com/", [new("authorization", "x")], Auth: new("bearer", Token: "t")), "auth", ErrorCodes.DuplicateName);
    }

    [Fact]
    public void Bodies_by_type()
    {
        var json = Read(new("POST", "https://example.com/", Body: new("json", """{"a":1}""")));
        Assert.Equal((RequestBodyType.Json, """{"a":1}"""), (json.BodyType, json.Body));

        var form = Read(new("PUT", "https://example.com/", Body: new("form", Form: [new("a b", "c&d"), new("e", "")])));
        Assert.Equal((RequestBodyType.Form, "a+b=c%26d&e="), (form.BodyType, form.Body));

        var none = Read(new("POST", "https://example.com/", Body: new("none", "ignored")));
        Assert.Equal((RequestBodyType.None, (string?)null), (none.BodyType, none.Body));
    }

    [Fact]
    public void Invalid_bodies_are_refused()
    {
        AssertField(new("POST", "https://example.com/", Body: new("json", "{nope")), "body.content", ErrorCodes.InvalidFormat);
        AssertField(new("POST", "https://example.com/", Body: new("xml", "<a/>")), "body.type", ErrorCodes.InvalidValue);
        AssertField(new("POST", "https://example.com/", Body: new("form", Form: [new(null, "x")])), "body.form[0].name", ErrorCodes.Required);
        AssertField(new("GET", "https://example.com/", Body: new("text", "x")), "body", ErrorCodes.NotAllowedForMethod);
    }
}

/// <summary>What of a request becomes a monitor, and what is said not to.</summary>
public sealed class RequestToMonitorTests
{
    private static readonly RunRequestReader _reader = new(RunHttpRequestTests.RunnerWorld.Limits);

    [Fact]
    public void A_get_with_headers_and_query_converts_completely_and_secrets_stay_secret()
    {
        var request = _reader.Read(new("GET", "https://example.com/h?a=1", [new("Accept", "text/plain"), new("X-Api-Key", "k")], Auth: new("bearer", Token: "t")));

        var conversion = RequestToMonitor.From(request, "Health", 300);

        Assert.Equal(("Health", "https://example.com/h?a=1", "GET", 300), (conversion.Input.Name, conversion.Input.Url, conversion.Input.Method, conversion.Input.IntervalSeconds));
        Assert.Equal(
            [("Accept", "text/plain", false), ("X-Api-Key", "k", true), ("Authorization", "Bearer t", true)],
            conversion.Input.Headers!.Select(h => (h!.Name, h.Value, h.IsSecret == true)));
        Assert.Empty(conversion.NotConverted);
    }

    [Fact]
    public void A_json_post_keeps_its_body_and_gets_its_content_type()
    {
        var conversion = RequestToMonitor.From(_reader.Read(new("POST", "https://example.com/", Body: new("json", "{}"))), "M", 300);
        Assert.Equal(("POST", "{}"), (conversion.Input.Method, conversion.Input.Body));
        Assert.Contains(conversion.Input.Headers!, h => h!.Name == "Content-Type" && h.Value == "application/json");
    }

    [Theory]
    [InlineData("PUT")]
    [InlineData("PATCH")]
    [InlineData("DELETE")]
    [InlineData("OPTIONS")]
    public void Methods_that_monitors_do_not_have_cannot_be_converted(string method)
    {
        var error = Assert.Throws<DomainException>(() => RequestToMonitor.From(_reader.Read(new(method, "https://example.com/")), "M", 300));
        Assert.Contains(error.Errors, e => e.Field == "method" && e.Code == ErrorCodes.NotSupportedByMonitors);
    }

    [Fact]
    public void From_the_history_secret_values_were_never_stored_so_they_are_left_out_and_named()
    {
        var request = _reader.Read(new(
            "POST",
            "https://example.com/p?page=2&token=t",
            [new("Accept", "a"), new("X-Api-Key", "k")],
            Body: new("form", Form: [new("user", "ann"), new("password", "pw")]),
            Auth: new("bearer", Token: "t")));
        var run = RequestRun.Record(request, Guid.NewGuid(), new RunSummary(200, null, 1), DateTimeOffset.UnixEpoch, 1024);

        var conversion = RequestToMonitor.From(run, "M", 300);

        Assert.Equal("https://example.com/p?page=2", conversion.Input.Url);
        Assert.Equal(["Accept"], conversion.Input.Headers!.Select(h => h!.Name));
        Assert.Null(conversion.Input.Body);
        Assert.Equal(
            ["query:token", "header:X-Api-Key", "header:Authorization", "body"],
            conversion.NotConverted.Select(n => n.Part));
        Assert.All(conversion.NotConverted, n => Assert.False(string.IsNullOrWhiteSpace(n.Reason)));
    }
}
