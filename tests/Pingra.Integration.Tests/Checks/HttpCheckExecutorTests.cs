using System.Diagnostics;
using System.IO.Compression;
using System.Net;
using System.Net.Sockets;
using Microsoft.AspNetCore.Http;
using Pingra.Application.Checks;
using Pingra.Domain.Checks;
using Pingra.Domain.Monitors;

namespace Pingra.Integration.Tests.Checks;

/// <summary>The real executor against servers of this process. Needs no container and no network.</summary>
public sealed class HttpCheckExecutorTests : IAsyncDisposable
{
    private const int Limit = 64 * 1024;

    private readonly CheckLab _lab = new();

    public ValueTask DisposeAsync() => _lab.DisposeAsync();

    private static CheckHeader Secret(string name) => new(name, $"secret-of-{name}", true);

    private static CheckHeader Plain(string name) => new(name, $"plain-{name}", false);

    private static void AssertFailed(CheckErrorType type, CheckExchange exchange)
    {
        Assert.Equal(type, exchange.Failure?.Type);
        Assert.Null(exchange.Observation);
        var message = exchange.Failure!.Message;
        Assert.InRange(message.Length, 1, 200);
        Assert.All(
            new[] { "127.0.0.1", "secret-of", "plain-", "token", "localhost", ".test" },
            s => Assert.DoesNotContain(s, message, StringComparison.Ordinal));
    }

    [Theory]
    [InlineData(200, true)]
    [InlineData(204, true)]
    [InlineData(404, false)]
    [InlineData(500, false)]
    public async Task Reports_the_status(int status, bool success)
    {
        var server = await _lab.ServeAsync(context =>
        {
            context.Response.StatusCode = status;
            return Task.CompletedTask;
        });
        var request = CheckLab.Request($"http://localhost:{server.Port}/");

        var exchange = await _lab.SendAsync(request);

        Assert.Equal(status, exchange.Observation?.StatusCode);
        Assert.InRange(exchange.Observation!.ResponseMs, 0, 9_000);
        Assert.Equal(success, _lab.Evaluate(request, exchange).Success);
    }

    [Theory]
    [InlineData(MonitorMethod.GET, null, "")]
    [InlineData(MonitorMethod.HEAD, null, "")]
    [InlineData(MonitorMethod.POST, "{\"a\":\"ä\"}", "{\"a\":\"ä\"}")]
    [InlineData(MonitorMethod.POST, null, "")]
    public async Task Sends_method_headers_and_body(MonitorMethod method, string? body, string received)
    {
        var server = await _lab.ServeAsync(_ => Task.CompletedTask);
        await _lab.SendAsync(CheckLab.Request(
            $"http://localhost:{server.Port}/p?q=1", method, body: body, headers: [Secret("X-Key"), Plain("Accept"), new CheckHeader("Content-Type", "application/json", false)]));

        var request = Assert.Single(server.Requests);
        Assert.Equal((method.ToString(), "/p?q=1", received), (request.Method, request.Path, request.Body));
        Assert.Equal(("secret-of-X-Key", "plain-Accept"), (request.Headers["X-Key"], request.Headers["Accept"]));
        Assert.Equal("Pingra/1.0", request.Headers["User-Agent"]);
        Assert.Equal(method is MonitorMethod.POST, request.Headers.ContainsKey("Content-Type"));
        Assert.Equal($"localhost:{server.Port}", request.Headers["Host"]);
        Assert.False(request.Headers.ContainsKey("traceparent"));
    }

    [Fact]
    public async Task The_user_agent_can_be_chosen()
    {
        var server = await _lab.ServeAsync(_ => Task.CompletedTask);
        await _lab.SendAsync(CheckLab.Request($"http://localhost:{server.Port}/", headers: new CheckHeader("user-agent", "Mine/2", false)));
        Assert.Equal("Mine/2", Assert.Single(server.Requests).Headers["User-Agent"]);
    }

    [Fact]
    public async Task Cookies_are_not_kept()
    {
        var server = await _lab.ServeAsync(context =>
        {
            context.Response.Headers.SetCookie = "session=1; Path=/";
            return Task.CompletedTask;
        });
        await _lab.SendAsync(CheckLab.Request($"http://localhost:{server.Port}/"));
        await _lab.SendAsync(CheckLab.Request($"http://localhost:{server.Port}/"));
        Assert.All(server.Requests, r => Assert.False(r.Headers.ContainsKey("Cookie")));
    }

    // ---- time

    [Fact]
    public async Task A_slow_answer_is_measured()
    {
        var server = await _lab.ServeAsync(context => Task.Delay(400, context.RequestAborted));
        var exchange = await _lab.SendAsync(CheckLab.Request($"http://localhost:{server.Port}/"));
        Assert.InRange(exchange.Observation!.ResponseMs, 380, 9_000);
    }

    [Fact]
    public async Task No_answer_in_time_is_a_timeout()
    {
        var server = await _lab.ServeAsync(context => Task.Delay(Timeout.Infinite, context.RequestAborted));
        var watch = Stopwatch.StartNew();
        AssertFailed(CheckErrorType.Timeout, await _lab.SendAsync(CheckLab.Request($"http://localhost:{server.Port}/", seconds: 0.5)));
        Assert.InRange(watch.ElapsedMilliseconds, 400, 5_000);
    }

    [Fact]
    public async Task A_body_that_trickles_forever_is_a_timeout()
    {
        var server = await _lab.ServeAsync(async context =>
        {
            while (!context.RequestAborted.IsCancellationRequested)
            {
                await context.Response.WriteAsync("x", context.RequestAborted);
                await context.Response.Body.FlushAsync(context.RequestAborted);
                await Task.Delay(20, context.RequestAborted);
            }
        });
        var watch = Stopwatch.StartNew();
        AssertFailed(CheckErrorType.Timeout, await _lab.SendAsync(
            CheckLab.Request($"http://localhost:{server.Port}/", contains: "never", seconds: 0.7)));
        Assert.InRange(watch.ElapsedMilliseconds, 600, 5_000);
    }

    [Fact]
    public async Task The_timeout_covers_the_whole_redirect_chain()
    {
        var server = await _lab.ServeAsync(async context =>
        {
            await Task.Delay(300, context.RequestAborted);
            await CheckLab.Redirect(302, "/again")(context);
        });
        AssertFailed(CheckErrorType.Timeout, await _lab.SendAsync(CheckLab.Request($"http://localhost:{server.Port}/", seconds: 0.7)));
    }

    [Fact]
    public async Task Cancelling_from_outside_is_not_a_result()
    {
        var server = await _lab.ServeAsync(context => Task.Delay(Timeout.Infinite, context.RequestAborted));
        using var stop = new CancellationTokenSource(200);
        await Assert.ThrowsAnyAsync<OperationCanceledException>(
            () => _lab.Executor.ExecuteAsync(CheckLab.Request($"http://localhost:{server.Port}/"), stop.Token));
    }

    // ---- connection

    [Fact]
    public async Task A_closed_port_is_a_connect_failure()
    {
        using var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        var port = ((IPEndPoint)listener.LocalEndpoint).Port;
        listener.Stop();
        AssertFailed(CheckErrorType.Connect, await _lab.SendAsync(CheckLab.Request($"http://localhost:{port}/")));
    }

    [Fact]
    public async Task An_unknown_name_is_a_dns_failure()
    {
        AssertFailed(CheckErrorType.Dns, await _lab.SendAsync(CheckLab.Request("http://unknown.test/?token=1")));
        Assert.Empty(_lab.Connector.Attempts);
    }

    [Fact]
    public async Task The_next_address_is_tried()
    {
        var server = await _lab.ServeAsync(_ => Task.CompletedTask);
        _lab.Dns.Answer("localhost", "8.8.8.8", "127.0.0.1");
        await _lab.Dns.ResolveAsync("localhost", TestContext.Current.CancellationToken); // uses up the first answer

        var exchange = await _lab.SendAsync(CheckLab.Request($"http://localhost:{server.Port}/"));

        Assert.Equal(200, exchange.Observation?.StatusCode);
        Assert.Equal(["8.8.8.8", "127.0.0.1"], _lab.Connector.Attempts.Select(a => a.Address.ToString()));
    }

    [Fact]
    public async Task An_address_that_does_not_answer_leaves_time_for_the_next()
    {
        await using var lab = new CheckLab(new() { ["Checks:AddressConnectTimeout"] = "00:00:00.300" });
        var server = await lab.ServeAsync(_ => Task.CompletedTask);
        lab.Connector.Silent = IPAddress.Parse("8.8.8.8");
        lab.Dns.Answer("dual.test", "8.8.8.8", "9.9.9.9").Answer("localhost", "8.8.8.8", "127.0.0.1");
        await lab.Dns.ResolveAsync("localhost", TestContext.Current.CancellationToken); // uses up the first answer

        Assert.Equal(200, (await lab.SendAsync(CheckLab.Request($"http://localhost:{server.Port}/"))).Observation?.StatusCode);
        AssertFailed(CheckErrorType.Connect, await lab.SendAsync(CheckLab.Request("http://dual.test/")));
        Assert.Equal(["8.8.8.8", "127.0.0.1", "8.8.8.8", "9.9.9.9"], lab.Connector.Attempts.Select(a => a.Address.ToString()));
    }

    [Fact]
    public async Task A_monitor_timeout_that_is_shorter_wins()
    {
        _lab.Connector.Silent = IPAddress.Parse("8.8.8.8");
        _lab.Dns.Answer("silent.test", "8.8.8.8");
        var watch = Stopwatch.StartNew();
        AssertFailed(CheckErrorType.Timeout, await _lab.SendAsync(CheckLab.Request("http://silent.test/", seconds: 0.5)));
        Assert.InRange(watch.ElapsedMilliseconds, 400, 4_000);
    }

    [Theory]
    [InlineData("00:00:00")]
    [InlineData("00:00:11")]
    public async Task An_impossible_connect_timeout_is_refused(string value)
    {
        await using var lab = new CheckLab(new() { ["Checks:AddressConnectTimeout"] = value });
        Assert.Throws<Microsoft.Extensions.Options.OptionsValidationException>(() => lab.Executor);
    }

    [Theory]
    [InlineData("localhost")]
    [InlineData("another.name")]
    public async Task An_untrusted_certificate_is_a_tls_failure(string name)
    {
        using var certificate = CheckLab.SelfSigned(name);
        var server = await _lab.ServeAsync(_ => Task.CompletedTask, certificate);
        AssertFailed(CheckErrorType.Tls, await _lab.SendAsync(CheckLab.Request($"https://localhost:{server.Port}/", headers: Secret("X-Key"))));
        Assert.Empty(server.Requests);
    }

    [Fact]
    public async Task Plain_http_on_the_tls_port_is_a_tls_failure()
    {
        var server = await _lab.ServeAsync(_ => Task.CompletedTask);
        AssertFailed(CheckErrorType.Tls, await _lab.SendAsync(CheckLab.Request($"https://localhost:{server.Port}/")));
    }

    [Theory]
    [InlineData("SSH-2.0-OpenSSH_9.9\r\n")]
    [InlineData("HTTP/1.1 200 OK\r\nContent-Length: 100\r\n\r\nshort")]
    public async Task An_invalid_answer_is_a_connect_failure(string answer)
    {
        using var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        var serving = Task.Run(async () =>
        {
            using var client = await listener.AcceptTcpClientAsync();
            var stream = client.GetStream();
            await stream.ReadAtLeastAsync(new byte[4096], 1);
            await stream.WriteAsync(System.Text.Encoding.ASCII.GetBytes(answer));
        }, TestContext.Current.CancellationToken);
        var port = ((IPEndPoint)listener.LocalEndpoint).Port;
        AssertFailed(CheckErrorType.Connect, await _lab.SendAsync(CheckLab.Request($"http://localhost:{port}/", contains: "x")));
        await serving;
    }

    [Fact]
    public async Task Huge_response_headers_are_refused()
    {
        var server = await _lab.ServeAsync(context =>
        {
            for (var i = 0; i < 50; i++)
            {
                context.Response.Headers[$"X-{i}"] = new string('a', 1024);
            }

            return Task.CompletedTask;
        });
        AssertFailed(CheckErrorType.Connect, await _lab.SendAsync(CheckLab.Request($"http://localhost:{server.Port}/")));
    }

    // ---- body

    [Theory]
    [InlineData(Limit - 6, true)]
    [InlineData(Limit - 5, false)]
    [InlineData(Limit, false)]
    [InlineData(Limit * 4, false)]
    public async Task Text_is_found_only_within_the_limit(int offset, bool found)
    {
        var server = await _lab.ServeAsync(context => context.Response.WriteAsync(new string('x', offset) + "needle" + new string('y', 1000)));
        var request = CheckLab.Request($"http://localhost:{server.Port}/", contains: "needle");
        var exchange = await _lab.SendAsync(request);
        Assert.True(exchange.Observation!.Body!.Length <= Limit);
        Assert.Equal(found ? null : CheckErrorType.BodyMismatch, _lab.Evaluate(request, exchange).Failure?.Type);
    }

    [Fact]
    public async Task An_endless_body_is_not_read_to_its_end()
    {
        long sent = 0;
        var chunk = new byte[16 * 1024];
        var server = await _lab.ServeAsync(async context =>
        {
            while (!context.RequestAborted.IsCancellationRequested && sent < 2L * 1024 * 1024 * 1024)
            {
                await context.Response.Body.WriteAsync(chunk, context.RequestAborted);
                await context.Response.Body.FlushAsync(context.RequestAborted);
                sent += chunk.Length;
            }
        });
        var exchange = await _lab.SendAsync(CheckLab.Request($"http://localhost:{server.Port}/", contains: "never"));
        Assert.Equal(Limit, exchange.Observation?.Body?.Length);
    }

    [Theory]
    [InlineData("gzip")]
    [InlineData("br")]
    [InlineData("deflate")]
    public async Task A_decompression_bomb_is_read_only_to_the_limit(string encoding)
    {
        // 200 MB of zeros, compressed while it is written. Only the compressed form is in memory here.
        var bomb = new MemoryStream();
        await using (Stream compressor = encoding switch
        {
            "gzip" => new GZipStream(bomb, CompressionLevel.Fastest, true),
            "br" => new BrotliStream(bomb, CompressionLevel.Fastest, true),
            _ => new ZLibStream(bomb, CompressionLevel.Fastest, true),
        })
        {
            var zeros = new byte[1024 * 1024];
            for (var i = 0; i < 200; i++)
            {
                await compressor.WriteAsync(zeros, TestContext.Current.CancellationToken);
            }
        }

        var server = await _lab.ServeAsync(async context =>
        {
            context.Response.Headers.ContentEncoding = encoding;
            await context.Response.Body.WriteAsync(bomb.ToArray(), context.RequestAborted);
        });
        var before = GC.GetTotalAllocatedBytes(true);
        var exchange = await _lab.SendAsync(CheckLab.Request($"http://localhost:{server.Port}/", contains: "never"));

        Assert.Equal(Limit, exchange.Observation?.Body?.Length);
        Assert.InRange(GC.GetTotalAllocatedBytes(true) - before, 0, 40L * 1024 * 1024);
    }

    [Fact]
    public async Task Compressed_text_is_found()
    {
        var server = await _lab.ServeAsync(async context =>
        {
            context.Response.Headers.ContentEncoding = "gzip";
            await using var gzip = new GZipStream(context.Response.Body, CompressionLevel.Fastest);
            await gzip.WriteAsync("the needle"u8.ToArray());
        });
        var request = CheckLab.Request($"http://localhost:{server.Port}/", contains: "needle");
        Assert.True(_lab.Evaluate(request, await _lab.SendAsync(request)).Success);
    }

    [Fact]
    public async Task A_broken_compression_is_a_body_mismatch()
    {
        var server = await _lab.ServeAsync(async context =>
        {
            context.Response.Headers.ContentEncoding = "gzip";
            await context.Response.WriteAsync("this is not gzip");
        });
        AssertFailed(CheckErrorType.BodyMismatch, await _lab.SendAsync(CheckLab.Request($"http://localhost:{server.Port}/", contains: "x")));
    }

    [Theory]
    [InlineData(MonitorMethod.GET, null)]
    [InlineData(MonitorMethod.HEAD, "text")]
    public async Task Without_need_the_body_is_not_read(MonitorMethod method, string? contains)
    {
        // The headers arrive, the body never ends. Reading it would be a timeout.
        var server = await _lab.ServeAsync(async context =>
        {
            await context.Response.StartAsync(context.RequestAborted);
            await context.Response.Body.FlushAsync(context.RequestAborted);
            await Task.Delay(Timeout.Infinite, context.RequestAborted);
        });
        var exchange = await _lab.SendAsync(CheckLab.Request($"http://localhost:{server.Port}/", method, contains: contains, seconds: 3));
        Assert.Equal(200, exchange.Observation?.StatusCode);
        Assert.Null(exchange.Observation!.Body);
    }

    // ---- redirects

    [Fact]
    public async Task A_chain_on_the_same_origin_keeps_all_headers()
    {
        var server = await _lab.ServeAsync(new Dictionary<string, RequestDelegate>
        {
            ["/a"] = CheckLab.Redirect(302, "/b?x=1"),
            ["/b"] = CheckLab.Redirect(307, "c"),
        });
        var exchange = await _lab.SendAsync(CheckLab.Request(
            $"http://localhost:{server.Port}/a", headers: [Secret("X-Key"), Plain("Authorization"), Plain("X-Plain")]));

        Assert.Equal(200, exchange.Observation?.StatusCode);
        Assert.Equal(["/a", "/b?x=1", "/c"], server.Requests.Select(r => r.Path));
        Assert.All(server.Requests, r => Assert.True(
            r.Headers.ContainsKey("X-Key") && r.Headers.ContainsKey("Authorization") && r.Headers.ContainsKey("X-Plain")));
    }

    [Theory]
    [InlineData(301)]
    [InlineData(302)]
    [InlineData(303)]
    [InlineData(307)]
    [InlineData(308)]
    public async Task Credentials_never_reach_another_origin(int status)
    {
        // The other origin sends the check back: what was dropped stays dropped.
        TestServer? first = null;
        var other = await _lab.ServeAsync(context => CheckLab.Redirect(status, $"http://localhost:{first!.Port}/back")(context));
        first = await _lab.ServeAsync(new Dictionary<string, RequestDelegate>
        {
            ["/"] = CheckLab.Redirect(status, $"http://localhost:{other.Port}/other"),
        });

        var exchange = await _lab.SendAsync(CheckLab.Request(
            $"http://localhost:{first.Port}/",
            headers: [Secret("X-Key"), Plain("authorization"), Plain("Cookie"), Plain("Proxy-Authorization"), Plain("X-Plain")]));

        Assert.Equal(200, exchange.Observation?.StatusCode);
        var start = first.Requests.First();
        Assert.All(new[] { "X-Key", "Authorization", "Cookie", "X-Plain" }, name => Assert.True(start.Headers.ContainsKey(name), name));
        var later = new[] { Assert.Single(other.Requests), first.Requests.Last() };
        Assert.Equal("/back", later[1].Path);
        Assert.All(later, request =>
        {
            Assert.All(
                new[] { "X-Key", "Authorization", "Cookie", "Proxy-Authorization" },
                name => Assert.False(request.Headers.ContainsKey(name), name));
            Assert.DoesNotContain(request.Headers.Values, v => v.Contains("secret-of", StringComparison.Ordinal));
            Assert.Equal("plain-X-Plain", request.Headers["X-Plain"]);
            Assert.False(request.Headers.ContainsKey("Referer"));
        });
    }

    [Fact]
    public async Task Another_host_name_is_another_origin()
    {
        var server = await _lab.ServeAsync(_ => Task.CompletedTask);
        var first = await _lab.ServeAsync(CheckLab.Redirect(302, $"http://other.test:{server.Port}/"));
        await _lab.SendAsync(CheckLab.Request($"http://localhost:{first.Port}/", headers: Secret("X-Key")));
        Assert.False(Assert.Single(server.Requests).Headers.ContainsKey("X-Key"));
    }

    [Theory]
    [InlineData("http://127.0.0.1:{0}/")]
    [InlineData("http://2130706433:{0}/")]
    [InlineData("http://0x7f000001:{0}/")]
    [InlineData("http://127.1:{0}/")]
    [InlineData("http://[::1]:{0}/")]
    [InlineData("http://[::ffff:127.0.0.1]:{0}/")]
    [InlineData("http://0:{0}/")]
    [InlineData("http://internal.test:{0}/")]
    [InlineData("http://127.0.0.1.:{0}/")]
    [InlineData("http://169.254.169.254/latest/meta-data/")]
    [InlineData("//127.0.0.1:{0}/")]
    [InlineData("file:///etc/passwd")]
    [InlineData("ftp://localhost/")]
    [InlineData("gopher://localhost/")]
    [InlineData("http://user:pass@localhost:{0}/")]
    public async Task A_redirect_to_a_forbidden_target_is_blocked(string location)
    {
        var target = await _lab.ServeAsync(_ => Task.CompletedTask);
        var first = await _lab.ServeAsync(CheckLab.Redirect(
            302, string.Format(System.Globalization.CultureInfo.InvariantCulture, location, target.Port)));

        AssertFailed(CheckErrorType.Blocked, await _lab.SendAsync(CheckLab.Request($"http://localhost:{first.Port}/", headers: Secret("X-Key"))));

        Assert.Empty(target.Requests);
        Assert.All(_lab.Connector.Attempts, a => Assert.Equal(first.Port, a.Port));
    }

    [Theory]
    [InlineData(@"\\127.0.0.1:{0}\")]
    [InlineData(@"/\127.0.0.1:{0}/")]
    [InlineData(@"\/127.0.0.1:{0}/")]
    [InlineData(@"http:\\127.0.0.1:{0}/")]
    [InlineData("http:127.0.0.1:{0}/")]
    [InlineData("http:/127.0.0.1:{0}/")]
    [InlineData("http:///127.0.0.1:{0}/")]
    [InlineData("HTTP://127.0.0.1:{0}/")]
    [InlineData("http://localhost@127.0.0.1:{0}/")]
    [InlineData("http://127.0.0.1:{0}#@localhost/")]
    [InlineData("http://internal.test:{0}/?x=@localhost")]
    [InlineData("http://127.0.0.1\t:{0}/")]
    [InlineData("javascript:alert(1)")]
    [InlineData("::not a url::")]
    public async Task However_a_redirect_is_spelled_no_other_server_is_contacted(string location)
    {
        var target = await _lab.ServeAsync(_ => Task.CompletedTask);
        var port = target.Port.ToString(System.Globalization.CultureInfo.InvariantCulture);
        var first = await _lab.ServeAsync(new Dictionary<string, RequestDelegate>
        {
            ["/"] = CheckLab.Redirect(302, location.Replace("{0}", port, StringComparison.Ordinal)),
        });

        await _lab.SendAsync(CheckLab.Request($"http://localhost:{first.Port}/"));

        Assert.Equal("/", first.Requests.First().Path);
        Assert.Empty(target.Requests);
        Assert.All(_lab.Connector.Attempts, a => Assert.Equal(first.Port, a.Port));
    }

    [Theory]
    [InlineData(301, "GET", "")]
    [InlineData(302, "GET", "")]
    [InlineData(303, "GET", "")]
    [InlineData(307, "POST", "the body")]
    [InlineData(308, "POST", "the body")]
    public async Task Post_after_a_redirect(int status, string method, string body)
    {
        var server = await _lab.ServeAsync(new Dictionary<string, RequestDelegate> { ["/"] = CheckLab.Redirect(status, "/next") });
        await _lab.SendAsync(CheckLab.Request(
            $"http://localhost:{server.Port}/", MonitorMethod.POST, body: "the body", headers: new CheckHeader("Content-Type", "text/plain", false)));
        var next = server.Requests.Last();
        Assert.Equal(("/next", method, body), (next.Path, next.Method, next.Body));
        Assert.Equal(method == "POST", next.Headers.ContainsKey("Content-Type"));
    }

    [Theory]
    [InlineData(307)]
    [InlineData(308)]
    public async Task A_body_is_never_sent_to_another_origin(int status)
    {
        var other = await _lab.ServeAsync(_ => Task.CompletedTask);
        var first = await _lab.ServeAsync(CheckLab.Redirect(status, $"http://localhost:{other.Port}/"));

        AssertFailed(CheckErrorType.Blocked, await _lab.SendAsync(
            CheckLab.Request($"http://localhost:{first.Port}/", MonitorMethod.POST, body: "secret-of-the-body")));

        Assert.Empty(other.Requests);
        Assert.Equal("secret-of-the-body", Assert.Single(first.Requests).Body);
    }

    [Theory]
    [InlineData(MonitorMethod.POST, 307)]
    [InlineData(MonitorMethod.GET, 308)]
    public async Task Without_a_body_such_a_redirect_is_followed(MonitorMethod method, int status)
    {
        var other = await _lab.ServeAsync(_ => Task.CompletedTask);
        var first = await _lab.ServeAsync(CheckLab.Redirect(status, $"http://localhost:{other.Port}/"));
        Assert.Equal(200, (await _lab.SendAsync(CheckLab.Request($"http://localhost:{first.Port}/", method))).Observation?.StatusCode);
        Assert.Equal((method.ToString(), ""), (Assert.Single(other.Requests).Method, other.Requests.First().Body));
    }

    [Theory]
    [InlineData(301)]
    [InlineData(302)]
    [InlineData(303)]
    public async Task A_post_that_becomes_get_goes_to_another_origin_without_the_body(int status)
    {
        var other = await _lab.ServeAsync(_ => Task.CompletedTask);
        var first = await _lab.ServeAsync(CheckLab.Redirect(status, $"http://localhost:{other.Port}/"));
        await _lab.SendAsync(CheckLab.Request($"http://localhost:{first.Port}/", MonitorMethod.POST, body: "secret-of-the-body"));
        Assert.Equal(("GET", ""), (Assert.Single(other.Requests).Method, other.Requests.First().Body));
    }

    [Fact]
    public async Task Head_stays_head()
    {
        var server = await _lab.ServeAsync(new Dictionary<string, RequestDelegate> { ["/"] = CheckLab.Redirect(303, "/next") });
        await _lab.SendAsync(CheckLab.Request($"http://localhost:{server.Port}/", MonitorMethod.HEAD));
        Assert.Equal(["HEAD", "HEAD"], server.Requests.Select(r => r.Method));
    }

    [Theory]
    [InlineData(5, true)]
    [InlineData(6, false)]
    public async Task Five_redirects_are_followed_and_not_more(int redirects, bool arrives)
    {
        var server = await _lab.ServeAsync(context =>
        {
            var n = int.Parse(context.Request.Path.Value![1..], System.Globalization.CultureInfo.InvariantCulture);
            return n == 0 ? Task.CompletedTask : CheckLab.Redirect(302, $"/{n - 1}")(context);
        });
        var exchange = await _lab.SendAsync(CheckLab.Request($"http://localhost:{server.Port}/{redirects}"));
        Assert.Equal(6, server.Requests.Count);
        if (arrives)
        {
            Assert.Equal(200, exchange.Observation?.StatusCode);
        }
        else
        {
            AssertFailed(CheckErrorType.TooManyRedirects, exchange);
        }
    }

    [Theory]
    [InlineData("301")]
    [InlineData("300-399")]
    [InlineData("200,301")]
    public async Task An_expected_redirect_is_the_answer(string expected)
    {
        var server = await _lab.ServeAsync(CheckLab.Redirect(301, "http://169.254.169.254/"));
        var request = CheckLab.Request($"http://localhost:{server.Port}/", status: expected);
        var exchange = await _lab.SendAsync(request);
        Assert.Equal(301, exchange.Observation?.StatusCode);
        Assert.True(_lab.Evaluate(request, exchange).Success);
        Assert.Single(server.Requests);
        Assert.Single(_lab.Connector.Attempts);
    }

    [Theory]
    [InlineData(302, null)]
    [InlineData(304, "/next")]
    [InlineData(300, "/next")]
    public async Task What_cannot_be_followed_is_the_answer(int status, string? location)
    {
        var server = await _lab.ServeAsync(context =>
        {
            context.Response.StatusCode = status;
            context.Response.Headers.Location = location;
            return Task.CompletedTask;
        });
        Assert.Equal(status, (await _lab.SendAsync(CheckLab.Request($"http://localhost:{server.Port}/"))).Observation?.StatusCode);
        Assert.Single(server.Requests);
    }

    // ---- SSRF guard

    [Theory]
    [InlineData("127.0.0.1")]
    [InlineData("2130706433")]
    [InlineData("0x7f000001")]
    [InlineData("0177.0.0.1")]
    [InlineData("127.1")]
    [InlineData("127.0.0.1.")]
    [InlineData("08.0.0.1")]
    [InlineData("127。0。0。1")]
    [InlineData("[::1]")]
    [InlineData("[::ffff:127.0.0.1]")]
    [InlineData("[::127.0.0.1]")]
    [InlineData("0")]
    [InlineData("[::]")]
    [InlineData("internal.test")]
    [InlineData("localhost.")]
    public async Task Internal_targets_are_blocked_before_anything_connects(string host)
    {
        var server = await _lab.ServeAsync(_ => Task.CompletedTask);
        _lab.Dns.Answer("localhost.", "127.0.0.1").Answer("127.0.0.1.", "127.0.0.1").Answer("08.0.0.1", "127.0.0.1");
        AssertFailed(CheckErrorType.Blocked, await _lab.SendAsync(CheckLab.Request($"http://{host}:{server.Port}/", headers: Secret("X-Key"))));
        Assert.Empty(_lab.Connector.Attempts);
        Assert.Empty(server.Requests);
    }

    [Theory]
    [InlineData("10.0.0.1")]
    [InlineData("169.254.169.254")]
    [InlineData("fd00:ec2::254")]
    [InlineData("::ffff:127.0.0.1")]
    [InlineData("64:ff9b::7f00:1")]
    public async Task A_name_that_resolves_to_an_internal_address_is_blocked(string address)
    {
        _lab.Dns.Answer("rebind.test", address);
        AssertFailed(CheckErrorType.Blocked, await _lab.SendAsync(CheckLab.Request("http://rebind.test/")));
        Assert.Empty(_lab.Connector.Attempts);
    }

    public static TheoryData<int, bool> Ports()
    {
        var data = new TheoryData<int, bool>();
        foreach (var port in new[] { 21, 22, 23, 25, 110, 143, 445, 465, 587, 993, 995, 1433, 1521, 2049, 3306, 3389, 5432, 5900, 6379, 9200, 11211, 27017 })
        {
            data.Add(port, false);
        }

        foreach (var port in new[] { 1, 20, 24, 80, 443, 444, 3000, 5000, 5080, 5090, 5433, 8000, 8080, 8443, 9201, 65535 })
        {
            data.Add(port, true);
        }

        return data;
    }

    [Theory]
    [MemberData(nameof(Ports))]
    public async Task Ports_of_other_services_are_blocked_before_dns_is_asked(int port, bool allowed)
    {
        _lab.Dns.Answer("public.test", "8.8.8.8");
        var exchange = await _lab.SendAsync(CheckLab.Request($"http://public.test:{port}/"));
        if (allowed)
        {
            AssertFailed(CheckErrorType.Connect, exchange); // the connector of the tests reaches loopback only
            Assert.Equal(port, Assert.Single(_lab.Connector.Attempts).Port);
        }
        else
        {
            AssertFailed(CheckErrorType.Blocked, exchange);
            Assert.DoesNotContain($"{port}", exchange.Failure!.Message, StringComparison.Ordinal);
            Assert.Empty(_lab.Connector.Attempts);
            Assert.Empty(_lab.Dns.Questions);
        }
    }

    [Theory]
    [InlineData("https://public.test:22/")]
    [InlineData("http://8.8.8.8:6379/")]
    [InlineData("http://[2606:4700:4700::1111]:25/")]
    public async Task Blocked_ports_hold_for_every_scheme_and_for_addresses(string url)
    {
        AssertFailed(CheckErrorType.Blocked, await _lab.SendAsync(CheckLab.Request(url)));
        Assert.Empty(_lab.Connector.Attempts);
    }

    [Fact]
    public async Task A_redirect_to_a_blocked_port_is_blocked()
    {
        _lab.Dns.Answer("public.test", "8.8.8.8");
        var server = await _lab.ServeAsync(CheckLab.Redirect(302, "http://public.test:6379/"));
        AssertFailed(CheckErrorType.Blocked, await _lab.SendAsync(CheckLab.Request($"http://localhost:{server.Port}/")));
        Assert.Single(_lab.Connector.Attempts);
    }

    [Theory]
    [InlineData("localhost", CheckErrorType.Connect)]
    [InlineData("internal.test", CheckErrorType.Blocked)]
    public async Task Only_a_host_on_the_list_may_use_a_blocked_port(string host, CheckErrorType expected) =>
        AssertFailed(expected, await _lab.SendAsync(CheckLab.Request($"http://{host}:11211/")));

    [Fact]
    public async Task Configured_ports_replace_the_default_list()
    {
        await using var lab = new CheckLab(new() { ["Checks:BlockedPorts:0"] = "8080" });
        lab.Dns.Answer("public.test", "8.8.8.8");
        AssertFailed(CheckErrorType.Blocked, await lab.SendAsync(CheckLab.Request("http://public.test:8080/")));
        AssertFailed(CheckErrorType.Connect, await lab.SendAsync(CheckLab.Request("http://public.test:22/")));
    }

    [Fact]
    public async Task An_allowed_host_may_be_local_but_never_a_metadata_service()
    {
        _lab.Dns.Answer("localhost", "169.254.169.254");
        await _lab.Dns.ResolveAsync("localhost", TestContext.Current.CancellationToken);
        AssertFailed(CheckErrorType.Blocked, await _lab.SendAsync(CheckLab.Request("http://localhost/")));
        Assert.Empty(_lab.Connector.Attempts);
    }

    [Fact]
    public async Task From_a_mixed_answer_only_public_addresses_are_used()
    {
        _lab.Dns.Answer("mixed.test", "127.0.0.1", "8.8.8.8", "10.0.0.1", "9.9.9.9", "::1");
        AssertFailed(CheckErrorType.Connect, await _lab.SendAsync(CheckLab.Request("http://mixed.test/")));
        Assert.Equal(["8.8.8.8", "9.9.9.9"], _lab.Connector.Attempts.Select(a => a.Address.ToString()));
    }

    [Fact]
    public async Task Dns_rebinding_has_no_effect()
    {
        var server = await _lab.ServeAsync(_ => Task.CompletedTask);
        _lab.Dns.Answer("rebind.test", "8.8.8.8").Answer("rebind.test", "127.0.0.1");

        AssertFailed(CheckErrorType.Connect, await _lab.SendAsync(CheckLab.Request($"http://rebind.test:{server.Port}/")));

        Assert.Equal(["rebind.test"], _lab.Dns.Questions);
        Assert.Equal(["8.8.8.8"], _lab.Connector.Attempts.Select(a => a.Address.ToString()));

        // The second answer is judged on its own, too.
        AssertFailed(CheckErrorType.Blocked, await _lab.SendAsync(CheckLab.Request($"http://rebind.test:{server.Port}/")));
        Assert.Single(_lab.Connector.Attempts);
        Assert.Empty(server.Requests);
    }
}
