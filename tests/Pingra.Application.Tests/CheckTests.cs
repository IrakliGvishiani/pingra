using System.Net;
using Microsoft.Extensions.Logging;
using Pingra.Application.Checks;
using Pingra.Application.Security;
using Pingra.Domain.Checks;
using Pingra.Domain.Monitors;
using Pingra.Integration.Tests.Fixtures;

namespace Pingra.Application.Tests;

public sealed class OutboundTargetPolicyTests
{
    private readonly OutboundTargetPolicy _policy = new(["localhost", "demo-target"], [22, 25]);

    [Theory]
    [InlineData("example.com", "8.8.8.8", true)]
    [InlineData("example.com", "127.0.0.1", false)]
    [InlineData("example.com", "10.0.0.1", false)]
    [InlineData("example.com", "::ffff:10.0.0.1", false)]
    [InlineData("localhost", "127.0.0.1", true)]
    [InlineData("LOCALHOST", "::1", true)]
    [InlineData("demo-target", "172.18.0.4", true)]
    [InlineData("demo-target", "fd00::4", true)]
    [InlineData("demo-target", "8.8.8.8", true)]
    [InlineData("demo-target", "169.254.169.254", false)]
    [InlineData("demo-target", "fd00:ec2::254", false)]
    [InlineData("demo-target", "100.64.0.1", false)]
    [InlineData("demo-target", "0.0.0.0", false)]
    [InlineData("demo-target", "224.0.0.1", false)]
    [InlineData("localhost.", "127.0.0.1", false)]
    [InlineData("x.localhost", "127.0.0.1", false)]
    [InlineData("demo-target.example.com", "172.18.0.4", false)]
    [InlineData("127.0.0.1", "127.0.0.1", false)]
    public void Only_public_addresses_and_local_ones_of_named_hosts(string host, string address, bool allowed) =>
        Assert.Equal(allowed, _policy.Allows(host, IPAddress.Parse(address)));

    [Theory]
    [InlineData("example.com", 22, false)]
    [InlineData("example.com", 25, false)]
    [InlineData("example.com", 80, true)]
    [InlineData("demo-target", 22, true)]
    [InlineData("demo-target.example.com", 22, false)]
    public void Blocked_ports_are_open_only_for_named_hosts(string host, int port, bool allowed) =>
        Assert.Equal(allowed, _policy.AllowsPort(host, port));

    [Fact]
    public void Nothing_private_is_open_by_default() =>
        Assert.False(new OutboundTargetPolicy([], []).Allows("localhost", IPAddress.Loopback));
}

public sealed class CheckRequestTests
{
    private static CheckRequest Request(MonitorMethod method = MonitorMethod.GET, string status = "200-299", string url = "https://example.com/a") => new(
        MonitorUrl.Parse(url, "url", [])!,
        method,
        [
            new CheckHeader("X-Secret", "1", true),
            new CheckHeader("X-Plain", "2", false),
            new CheckHeader("authorization", "3", false),
            new CheckHeader("COOKIE", "4", false),
            new CheckHeader("Proxy-Authorization", "5", false),
        ],
        "body",
        new CheckExpectations(method, ExpectedStatus.FromStorage(status), null, null),
        TimeSpan.FromSeconds(1));

    private static string Names(CheckRequest request) => string.Join(',', request.Headers.Select(h => h.Name));

    private static MonitorUrl Url(string url) => MonitorUrl.Parse(url, "url", [])!;

    [Theory]
    [InlineData("https://example.com/b?x=1", true)]
    [InlineData("https://EXAMPLE.com:443/b", true)]
    [InlineData("http://example.com/a", false)]
    [InlineData("https://example.org/a", false)]
    [InlineData("https://sub.example.com/a", false)]
    [InlineData("https://example.com:8443/a", false)]
    public void Credentials_stay_with_their_origin(string target, bool sameOrigin) => Assert.Equal(
        sameOrigin ? "X-Secret,X-Plain,authorization,COOKIE,Proxy-Authorization" : "X-Plain",
        Names(Request().RedirectedTo(Url(target), 307)));

    [Fact]
    public void Dropped_credentials_do_not_come_back_when_the_chain_returns() => Assert.Equal(
        "X-Plain",
        Names(Request().RedirectedTo(Url("https://evil.example/"), 302).RedirectedTo(Url("https://example.com/a"), 302)));

    [Theory]
    [InlineData(MonitorMethod.POST, 301, MonitorMethod.GET, null)]
    [InlineData(MonitorMethod.POST, 302, MonitorMethod.GET, null)]
    [InlineData(MonitorMethod.POST, 303, MonitorMethod.GET, null)]
    [InlineData(MonitorMethod.POST, 307, MonitorMethod.POST, "body")]
    [InlineData(MonitorMethod.POST, 308, MonitorMethod.POST, "body")]
    [InlineData(MonitorMethod.HEAD, 303, MonitorMethod.HEAD, "body")]
    [InlineData(MonitorMethod.GET, 301, MonitorMethod.GET, "body")]
    public void Method_and_body_after_a_redirect(MonitorMethod method, int status, MonitorMethod expected, string? body)
    {
        var next = Request(method).RedirectedTo(Url("https://example.com/b"), status);
        Assert.Equal((expected, body), (next.Method, next.Body));
    }

    [Theory]
    [InlineData(307, "https://example.com/b", "body", false)]
    [InlineData(308, "https://EXAMPLE.com:443/b", "body", false)]
    [InlineData(307, "https://example.org/", "body", true)]
    [InlineData(308, "http://example.com/a", "body", true)]
    [InlineData(307, "https://example.com:8443/", "body", true)]
    [InlineData(307, "https://example.org/", "", false)]
    [InlineData(307, "https://example.org/", null, false)]
    [InlineData(301, "https://example.org/", "body", false)]
    [InlineData(302, "https://example.org/", "body", false)]
    [InlineData(303, "https://example.org/", "body", false)]
    public void The_body_never_goes_to_another_origin(int status, string target, string? body, bool refused)
    {
        var request = Request(MonitorMethod.POST) with { Body = body };
        Assert.Equal(refused, request.WouldTakeBodyTo(Url(target), status));
        if (!request.Url.HasSameOrigin(Url(target)))
        {
            Assert.Null(request.RedirectedTo(Url(target), status).Body); // also when the caller does not ask first
        }
    }

    [Theory]
    [InlineData(301, "200-299", true)]
    [InlineData(302, "200-299", true)]
    [InlineData(303, "200-299", true)]
    [InlineData(307, "200-299", true)]
    [InlineData(308, "200-299", true)]
    [InlineData(300, "200-299", false)]
    [InlineData(304, "200-299", false)]
    [InlineData(305, "200-299", false)]
    [InlineData(200, "200-299", false)]
    [InlineData(404, "200-299", false)]
    [InlineData(301, "301", false)]
    [InlineData(301, "200,300-399", false)]
    [InlineData(302, "301", true)]
    public void Only_redirects_that_are_not_expected_are_followed(int status, string expected, bool follows) =>
        Assert.Equal(follows, Request(status: expected).Follows(status));

    [Fact]
    public void Nothing_prints_values()
    {
        var request = Request(url: "https://example.com/?token=leak") with { Body = "leak" };
        Assert.DoesNotContain("leak", request.ToString(), StringComparison.Ordinal);
        Assert.DoesNotContain("leak", new CheckHeader("X", "leak", false).ToString(), StringComparison.Ordinal);
    }
}

public sealed class RunCheckTests
{
    private readonly FakeSecretProtector _protector = new();
    private readonly FakeExecutor _executor = new();
    private readonly ListLogger _logger = new();

    private RunCheck UseCase(ISecretProtector? protector = null) =>
        new(protector ?? _protector, _executor, new CheckEvaluator([new ExpectedStatusRule(), new BodyContainsRule()]), _logger);

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private Monitor Create(string? contains = null) => Monitor.Create(
        MonitorName.FromStorage("API"),
        MonitorTarget.Create(MonitorUrl.Parse("https://example.com/a", "url", []), MonitorMethod.POST, "the body", [])!,
        MonitorSchedule.Create(CheckInterval.FromStorage(300), 7, [])!,
        MonitorExpectations.Create(ExpectedStatus.Default, null, contains, 3, 2, [])!,
        [MonitorHeader.Plain("Accept", "x"), MonitorHeader.Secret("X-Token", _protector.Protect("hidden"))],
        new DateTimeOffset(2026, 12, 1, 0, 0, 0, TimeSpan.Zero));

    [Fact]
    public async Task Sends_what_the_monitor_says_with_decrypted_secrets()
    {
        var outcome = await UseCase().ExecuteAsync(Create(), Ct);

        Assert.True(outcome.Success);
        var request = _executor.Request!;
        Assert.Equal(("https://example.com/a", MonitorMethod.POST, "the body"), (request.Url.Value, request.Method, request.Body));
        Assert.Equal(TimeSpan.FromSeconds(7), request.Timeout);
        Assert.Equal([new CheckHeader("Accept", "x", false), new CheckHeader("X-Token", "hidden", true)], request.Headers);
        Assert.Empty(_logger.Lines);
    }

    [Fact]
    public async Task An_unreadable_secret_is_a_result_and_nothing_is_sent()
    {
        var outcome = await UseCase(new UnreadableProtector()).ExecuteAsync(Create(), Ct);
        Assert.Equal(CheckErrorType.ConfigurationError, outcome.Failure?.Type);
        Assert.Equal("Pingra could not read the monitor's secret settings. Re-enter the secret headers.", outcome.Failure!.Message);
        Assert.False(outcome.AffectsState);
        Assert.DoesNotContain("X-Token", outcome.Failure!.Message, StringComparison.Ordinal);
        Assert.Null(_executor.Request);
    }

    [Fact]
    public async Task Failures_of_the_executor_and_of_the_rules_are_outcomes()
    {
        _executor.Result = CheckExchange.Failed(CheckErrorType.Dns, "x");
        Assert.Equal(CheckErrorType.Dns, (await UseCase().ExecuteAsync(Create(), Ct)).Failure?.Type);

        _executor.Result = CheckExchange.Answered(new CheckObservation(500, 1, null));
        Assert.Equal(CheckErrorType.UnexpectedStatus, (await UseCase().ExecuteAsync(Create(), Ct)).Failure?.Type);

        _executor.Result = CheckExchange.Answered(new CheckObservation(200, 1, "no"));
        Assert.Equal(CheckErrorType.BodyMismatch, (await UseCase().ExecuteAsync(Create("text"), Ct)).Failure?.Type);
    }

    [Fact]
    public async Task Head_with_a_text_from_before_the_rule_ignores_it_and_warns_without_values()
    {
        var monitor = Create();
        typeof(Monitor).GetProperty(nameof(Monitor.Method))!.SetValue(monitor, MonitorMethod.HEAD);
        typeof(Monitor).GetProperty(nameof(Monitor.BodyContains))!.SetValue(monitor, "secret-text");

        Assert.True((await UseCase().ExecuteAsync(monitor, Ct)).Success);

        var line = Assert.Single(_logger.Lines);
        Assert.Contains(monitor.Id.ToString(), line, StringComparison.Ordinal);
        Assert.StartsWith("Warning", line, StringComparison.Ordinal);
        Assert.All(new[] { "secret-text", "hidden", "example.com", "the body" }, s => Assert.DoesNotContain(s, line, StringComparison.Ordinal));
    }

    private sealed class FakeExecutor : ICheckExecutor
    {
        public CheckRequest? Request { get; private set; }

        public CheckExchange Result { get; set; } = CheckExchange.Answered(new CheckObservation(200, 5, null));

        public Task<CheckExchange> ExecuteAsync(CheckRequest request, CancellationToken ct)
        {
            Request = request;
            return Task.FromResult(Result);
        }
    }

    private sealed class UnreadableProtector : ISecretProtector
    {
        public ProtectedValue Protect(string plainText) => throw new NotSupportedException();

        public string Unprotect(ProtectedValue value) => throw new SecretUnreadableException();
    }

    private sealed class ListLogger : ILogger<RunCheck>
    {
        public List<string> Lines { get; } = [];

        public IDisposable? BeginScope<TState>(TState state)
            where TState : notnull => null;

        public bool IsEnabled(LogLevel logLevel) => true;

        public void Log<TState>(
            LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter) =>
            Lines.Add($"{logLevel} {formatter(state, exception)}");
    }
}
