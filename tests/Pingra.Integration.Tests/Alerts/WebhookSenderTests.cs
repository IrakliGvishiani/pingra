using System.Net;
using System.Security.Cryptography;
using System.Text;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using Pingra.Application.Alerts;
using Pingra.Application.Checks;
using Pingra.Application.Security;
using Pingra.Domain.Alerts;
using Pingra.Domain.Monitors;
using Pingra.Infrastructure.Checks;
using Pingra.Integration.Tests.Checks;
using Pingra.Integration.Tests.Fixtures;
using Pingra.Integration.Tests.Worker;

namespace Pingra.Integration.Tests.Alerts;

/// <summary>The real sender with a fake DNS. "localhost" is allowed to be local, nothing else is.</summary>
public sealed class WebhookLab : IAsyncDisposable
{
    public const string Secret = "change_me_webhook_secret";
    public const string Payload = "{\"event\": \"Opened\", \"name\": \"Überwachung\"}";

    private readonly WorkerNode _node;
    private readonly AsyncServiceScope _scope;
    private readonly List<TestServer> _servers = [];

    public WebhookLab(Dictionary<string, string?>? settings = null)
    {
        Dns.Answer("localhost", "127.0.0.1").Answer("internal.test", "127.0.0.1").Answer("public.test", "93.184.215.14");
        var all = new Dictionary<string, string?>
        {
            ["Checks:AllowedPrivateHosts:0"] = "localhost",
            ["Checks:AllowedPrivateHosts:1"] = "other.test",
        };
        foreach (var (key, value) in settings ?? [])
        {
            all[key] = value;
        }

        // The database is never used: senders for webhooks do not need it.
        _node = new WorkerNode("Host=unused", Time, null, all, Protector, configure: services => services
            .AddSingleton<IDnsResolver>(Dns)
            .AddSingleton<IEndpointConnector>(Connector));
        _scope = _node.Services.CreateAsyncScope();
    }

    public ShiftedTimeProvider Time { get; } = new();

    public FakeDnsResolver Dns { get; } = new();

    public RecordingConnector Connector { get; } = new();

    public ISecretProtector Protector { get; } = new FakeSecretProtector();

    /// <summary>The same for the whole process.</summary>
    public IAlertSender Sender => _scope.ServiceProvider.GetRequiredService<AlertSenders>().For(ChannelType.Webhook);

    public Guid DeliveryId { get; } = Guid.CreateVersion7();

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    public async Task<TestServer> ServeAsync(
        RequestDelegate handler, System.Security.Cryptography.X509Certificates.X509Certificate2? certificate = null)
    {
        var server = await TestServer.StartAsync(handler, certificate);
        _servers.Add(server);
        return server;
    }

    public Task<TestServer> AnswerAsync(int status) => ServeAsync(context =>
    {
        context.Response.StatusCode = status;
        return Task.CompletedTask;
    });

    public OutgoingAlert Alert(string url) => new(
        DeliveryId, AlertEvent.Opened, Payload, new AlertRecipient(ChannelType.Webhook, null, Protector.Protect(url), Protector.Protect(Secret)));

    public Task<SendResult> SendAsync(OutgoingAlert alert, CancellationToken? ct = null) => Sender.SendAsync(alert, ct ?? Ct);

    public Task<SendResult> SendAsync(string url) => SendAsync(Alert(url));

    /// <summary>Written from the documentation, without the code of the sender.</summary>
    public static string Sign(string secret, string time, string body)
    {
        using var hmac = new HMACSHA256(Encoding.UTF8.GetBytes(secret));
        return $"t={time},v1={Convert.ToHexString(hmac.ComputeHash(Encoding.UTF8.GetBytes($"{time}.{body}"))).ToLowerInvariant()}";
    }

    public string Logs() => string.Join('\n', _node.Logs.GetSnapshot().Select(l => l.Message + l.Exception));

    public async ValueTask DisposeAsync()
    {
        await _scope.DisposeAsync();
        await _node.DisposeAsync();
        foreach (var server in _servers)
        {
            await server.DisposeAsync();
        }
    }
}

public sealed class WebhookSenderTests : IAsyncLifetime
{
    private readonly WebhookLab _lab = new();

    public ValueTask InitializeAsync() => ValueTask.CompletedTask;

    public ValueTask DisposeAsync() => _lab.DisposeAsync();

    private static string? Failed(SendResult result)
    {
        Assert.Equal(SendStatus.Failed, result.Status);
        return result.Reason;
    }

    private static string? Rejected(SendResult result)
    {
        Assert.Equal(SendStatus.Rejected, result.Status);
        return result.Reason;
    }

    [Fact]
    public async Task Posts_the_payload_with_the_documented_headers()
    {
        _lab.Time.Offset = TimeSpan.FromDays(100);
        var server = await _lab.AnswerAsync(204);
        Assert.Equal(SendResult.Sent, await _lab.SendAsync($"http://localhost:{server.Port}/hooks/a?token=in-the-query"));

        var request = Assert.Single(server.Requests);
        Assert.Equal(("POST", "/hooks/a?token=in-the-query", WebhookLab.Payload), (request.Method, request.Path, request.Body));
        Assert.Equal("application/json", request.Headers["Content-Type"]);
        Assert.Equal("Pingra-Webhook/1.0", request.Headers["User-Agent"]);
        Assert.Equal("Opened", request.Headers["X-Pingra-Event"]);
        Assert.Equal(_lab.DeliveryId.ToString(), request.Headers["X-Pingra-Delivery"]);
        Assert.Equal(Encoding.UTF8.GetByteCount(WebhookLab.Payload).ToString(System.Globalization.CultureInfo.InvariantCulture), request.Headers["Content-Length"]);
        Assert.Equal(
            ["Content-Length", "Content-Type", "Host", "User-Agent", "X-Pingra-Delivery", "X-Pingra-Event", "X-Pingra-Signature", "X-Pingra-Timestamp"],
            request.Headers.Keys.Order(StringComparer.Ordinal));
    }

    [Fact]
    public async Task The_signature_belongs_to_the_time_the_body_and_the_secret()
    {
        _lab.Time.Offset = TimeSpan.FromDays(100);
        var server = await _lab.AnswerAsync(200);
        var before = _lab.Time.GetUtcNow().ToUnixTimeSeconds();
        await _lab.SendAsync($"http://localhost:{server.Port}/");

        var headers = Assert.Single(server.Requests).Headers;
        var time = headers["X-Pingra-Timestamp"];
        Assert.InRange(long.Parse(time, System.Globalization.CultureInfo.InvariantCulture), before, _lab.Time.GetUtcNow().ToUnixTimeSeconds());
        Assert.Equal(WebhookLab.Sign(WebhookLab.Secret, time, WebhookLab.Payload), headers["X-Pingra-Signature"]);
    }

    [Theory]
    [InlineData(200)]
    [InlineData(201)]
    [InlineData(202)]
    [InlineData(204)]
    [InlineData(299)]
    public async Task Every_2xx_is_success(int status)
    {
        var server = await _lab.AnswerAsync(status);
        Assert.Equal(SendResult.Sent, await _lab.SendAsync($"http://localhost:{server.Port}/"));
    }

    public static TheoryData<int> Statuses() => [.. Enumerable.Range(400, 200)];

    [Theory]
    [MemberData(nameof(Statuses))]
    public async Task Only_what_can_change_by_itself_is_tried_again(int status)
    {
        var server = await _lab.AnswerAsync(status);
        var result = await _lab.SendAsync($"http://localhost:{server.Port}/");
        var retry = status is 401 or 403 or 408 or 425 or 429 or >= 500;
        Assert.Equal((retry ? SendStatus.Failed : SendStatus.Rejected, $"status_{status}"), (result.Status, result.Reason));
    }

    [Theory]
    [InlineData(429, "120", 120)]
    [InlineData(503, "1", 1)]
    [InlineData(500, "3600", 3600)]
    [InlineData(408, "86400", 3600)]
    [InlineData(425, "0", null)]
    [InlineData(429, "-5", null)]
    [InlineData(429, "soon", null)]
    [InlineData(429, "99999999999999", null)]
    [InlineData(429, "", null)]
    [InlineData(429, "1.5", null)]
    [InlineData(429, "Fri, 01 Jan 2010 00:00:00 GMT", null)]
    [InlineData(401, "120", 120)]
    [InlineData(403, "120", 120)]
    [InlineData(404, "120", null)] // not tried again
    [InlineData(307, "120", null)]
    public async Task A_valid_retry_after_is_kept_up_to_an_hour(int status, string header, int? seconds)
    {
        var server = await _lab.ServeAsync(context =>
        {
            context.Response.StatusCode = status;
            context.Response.Headers.RetryAfter = header;
            return Task.CompletedTask;
        });
        var result = await _lab.SendAsync($"http://localhost:{server.Port}/");
        Assert.Equal(seconds, result.RetryAfter?.TotalSeconds);
    }

    [Theory]
    [InlineData(600, 600)]
    [InlineData(90_000, 3600)]
    public async Task Retry_after_can_be_a_date(int inSeconds, int expected)
    {
        _lab.Time.Offset = TimeSpan.FromDays(100); // a date of the machine's clock would be long over
        var server = await _lab.ServeAsync(context =>
        {
            context.Response.StatusCode = 503;
            context.Response.Headers.RetryAfter = _lab.Time.GetUtcNow().AddSeconds(inSeconds).ToString("R");
            return Task.CompletedTask;
        });
        Assert.InRange((await _lab.SendAsync($"http://localhost:{server.Port}/")).RetryAfter!.Value.TotalSeconds, expected - 5, expected);
    }

    [Theory]
    [InlineData(300)]
    [InlineData(301)]
    [InlineData(302)]
    [InlineData(303)]
    [InlineData(304)]
    [InlineData(307)]
    [InlineData(308)]
    public async Task Redirects_are_not_followed(int status)
    {
        var target = await _lab.AnswerAsync(200);
        var server = await _lab.ServeAsync(CheckLab.Redirect(status, $"http://localhost:{target.Port}/other"));
        Assert.Equal("redirect_not_followed", Failed(await _lab.SendAsync($"http://localhost:{server.Port}/")));
        Assert.Single(server.Requests);
        Assert.Empty(target.Requests);
        Assert.Single(_lab.Connector.Attempts);
    }

    [Theory]
    [InlineData("http://internal.test/")]
    [InlineData("http://169.254.169.254/latest/meta-data")]
    [InlineData("http://127.0.0.1/")]
    [InlineData("https://public.test/")]
    public async Task A_redirect_to_another_host_is_not_even_resolved(string location)
    {
        var server = await _lab.ServeAsync(CheckLab.Redirect(307, location));
        Assert.Equal("redirect_not_followed", Failed(await _lab.SendAsync($"http://localhost:{server.Port}/")));
        Assert.Equal(["localhost"], _lab.Dns.Questions);
        Assert.Single(_lab.Connector.Attempts);
    }

    [Theory]
    [InlineData("https://internal.test/")]
    [InlineData("https://127.0.0.1/")]
    [InlineData("https://10.0.0.5/")]
    [InlineData("https://169.254.169.254/")]
    [InlineData("https://[::1]/")]
    [InlineData("https://[fd00::1]/")]
    [InlineData("https://[::ffff:127.0.0.1]/")]
    public async Task Private_addresses_are_blocked(string url)
    {
        Assert.Equal("blocked", Rejected(await _lab.SendAsync(url)));
        Assert.Empty(_lab.Connector.Attempts);
    }

    [Theory]
    [InlineData(22)]
    [InlineData(25)]
    [InlineData(5432)]
    [InlineData(6379)]
    public async Task Ports_of_other_services_are_blocked_before_dns_is_asked(int port)
    {
        Assert.Equal("blocked", Rejected(await _lab.SendAsync($"https://public.test:{port}/")));
        Assert.Empty(_lab.Dns.Questions);
        Assert.Empty(_lab.Connector.Attempts);
    }

    [Fact]
    public async Task The_connection_goes_to_the_address_that_was_checked()
    {
        _lab.Dns.Answer("rebind.test", "93.184.215.14").Answer("rebind.test", "127.0.0.1");
        Assert.Equal("connect_failed", Failed(await _lab.SendAsync("https://rebind.test/")));
        Assert.Equal([new IPEndPoint(IPAddress.Parse("93.184.215.14"), 443)], _lab.Connector.Attempts);
        Assert.Equal("blocked", Rejected(await _lab.SendAsync("https://rebind.test/")));
        Assert.Single(_lab.Connector.Attempts);
    }

    [Fact]
    public async Task Plain_http_is_refused_unless_the_host_is_open_at_this_moment()
    {
        // Saved while the host was allowed, or written to the database by somebody else.
        Assert.Equal("blocked", Rejected(await _lab.SendAsync("http://public.test/")));
        Assert.Equal("blocked", Rejected(await _lab.SendAsync("ftp://localhost/")));
        Assert.Equal("url_invalid", Rejected(await _lab.SendAsync("https://user:pass@public.test/")));
        Assert.Equal("url_invalid", Rejected(await _lab.SendAsync("not a url")));
        Assert.Empty(_lab.Dns.Questions);
        Assert.Empty(_lab.Connector.Attempts);
    }

    [Fact]
    public async Task Names_and_connections_that_do_not_work()
    {
        Assert.Equal("dns_failed", Failed(await _lab.SendAsync("https://unknown.test/")));
        Assert.Equal("connect_failed", Failed(await _lab.SendAsync("https://public.test/")));
        var server = await _lab.ServeAsync(context =>
        {
            context.Abort();
            return Task.CompletedTask;
        });
        Assert.Equal("connect_failed", Failed(await _lab.SendAsync($"http://localhost:{server.Port}/")));
    }

    [Fact]
    public async Task Certificates_are_validated()
    {
        using var certificate = CheckLab.SelfSigned("localhost");
        var server = await _lab.ServeAsync(_ => Task.CompletedTask, certificate);
        Assert.Equal("tls_failed", Failed(await _lab.SendAsync($"https://localhost:{server.Port}/")));
        Assert.Empty(server.Requests);
    }

    [Fact]
    public async Task A_server_that_does_not_answer_is_a_timeout()
    {
        await using var lab = new WebhookLab(new() { ["Alerts:WebhookTimeout"] = "00:00:00.300" });
        var server = await lab.ServeAsync(context => Task.Delay(Timeout.Infinite, context.RequestAborted));
        var watch = System.Diagnostics.Stopwatch.StartNew();
        Assert.Equal("timeout", Failed(await lab.SendAsync($"http://localhost:{server.Port}/")));
        Assert.InRange(watch.Elapsed.TotalSeconds, 0.2, 5);
    }

    [Fact]
    public async Task An_address_that_does_not_answer_is_a_timeout()
    {
        await using var lab = new WebhookLab(new() { ["Alerts:WebhookTimeout"] = "00:00:00.300" });
        lab.Connector.Silent = IPAddress.Parse("93.184.215.14");
        Assert.Equal("timeout", Failed(await lab.SendAsync("https://public.test/")));
    }

    [Fact]
    public async Task The_answer_is_not_read()
    {
        var written = 0L;
        var server = await _lab.ServeAsync(async context =>
        {
            var chunk = new byte[64 * 1024];
            for (var i = 0; i < 4000 && !context.RequestAborted.IsCancellationRequested; i++)
            {
                await context.Response.Body.WriteAsync(chunk, context.RequestAborted);
                await context.Response.Body.FlushAsync(context.RequestAborted);
                Interlocked.Add(ref written, chunk.Length);
                await Task.Delay(1);
            }
        });
        var watch = System.Diagnostics.Stopwatch.StartNew();
        Assert.Equal(SendResult.Sent, await _lab.SendAsync($"http://localhost:{server.Port}/"));
        Assert.InRange(watch.Elapsed.TotalSeconds, 0, 3);
        await Task.Delay(300, TestContext.Current.CancellationToken);
        Assert.InRange(Interlocked.Read(ref written), 0, 100L * 64 * 1024); // the connection was closed
    }

    [Fact]
    public async Task A_slow_body_does_not_matter_but_slow_headers_do()
    {
        await using var lab = new WebhookLab(new() { ["Alerts:WebhookTimeout"] = "00:00:01" });
        var slowBody = await lab.ServeAsync(async context =>
        {
            await context.Response.Body.FlushAsync();
            await Task.Delay(Timeout.Infinite, context.RequestAborted);
        });
        Assert.Equal(SendResult.Sent, await lab.SendAsync($"http://localhost:{slowBody.Port}/"));
        var slowHeaders = await lab.ServeAsync(context => Task.Delay(3000, context.RequestAborted));
        Assert.Equal("timeout", Failed(await lab.SendAsync($"http://localhost:{slowHeaders.Port}/")));
    }

    [Fact]
    public async Task Too_many_headers_are_a_failure()
    {
        var server = await _lab.ServeAsync(context =>
        {
            context.Response.Headers["X-Big"] = new string('a', 40_000);
            return Task.CompletedTask;
        });
        Assert.Equal("connect_failed", Failed(await _lab.SendAsync($"http://localhost:{server.Port}/")));
    }

    [Fact]
    public async Task What_cannot_be_decrypted_is_tried_again_later()
    {
        var alert = _lab.Alert("https://public.test/");
        foreach (var recipient in new[]
        {
            alert.Recipient with { Url = new ProtectedValue("v1:lost-key:x") },
            alert.Recipient with { SigningSecret = new ProtectedValue("v1:lost-key:x") },
        })
        {
            Assert.Equal("secret_unreadable", Failed(await _lab.SendAsync(alert with { Recipient = recipient })));
        }

        Assert.Empty(_lab.Connector.Attempts);
    }

    [Fact]
    public async Task Nothing_is_logged_and_nothing_prints_itself()
    {
        var server = await _lab.AnswerAsync(500);
        var url = $"http://localhost:{server.Port}/secret-path?token=in-the-query";
        await _lab.SendAsync(url);
        await _lab.SendAsync("https://internal.test/secret-path");
        var alert = _lab.Alert(url);
        Assert.All(
            new[] { "secret-path", "in-the-query", WebhookLab.Secret, "Überwachung", "fake:" },
            s => Assert.DoesNotContain(s, $"{_lab.Logs()} {alert} {alert.Recipient}", StringComparison.Ordinal));
    }

    [Fact]
    public async Task Cancelling_is_a_cancellation()
    {
        var server = await _lab.ServeAsync(context => Task.Delay(Timeout.Infinite, context.RequestAborted));
        using var cancel = new CancellationTokenSource(200);
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => _lab.SendAsync(_lab.Alert($"http://localhost:{server.Port}/"), cancel.Token));
    }
}
