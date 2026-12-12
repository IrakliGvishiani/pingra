using System.IO.Compression;
using System.Text;
using Microsoft.AspNetCore.Http;
using Pingra.Application.Requests;
using Pingra.Domain.Requests;

namespace Pingra.Integration.Tests.Requests;

/// <summary>
/// The request runner against servers of this process, with the guard of the check engine (docs/ssrf.md). Every refusal is checked
/// by its specific code, and that nothing was connected that should not be. Needs no container and no network.
/// </summary>
public sealed class HttpRequestRunnerTests : IAsyncDisposable
{
    private readonly RunnerLab _lab = new();

    public ValueTask DisposeAsync() => _lab.DisposeAsync();

    private static RequestHeader Secret(string name) => new(name, $"secret-of-{name}", true);

    private static RequestHeader Plain(string name, string value = "plain") => new(name, value, false);

    private static RequestDelegate Redirect(int status, string location) => context =>
    {
        context.Response.StatusCode = status;
        context.Response.Headers.Location = location;
        return Task.CompletedTask;
    };

    private static void AssertFailed(string code, RunResult result)
    {
        Assert.True(result.Error?.Code == code, $"Expected {code}, got {result.Error?.Code ?? result.StatusCode?.ToString(System.Globalization.CultureInfo.InvariantCulture)}");
        Assert.Null(result.StatusCode);
        Assert.Null(result.Body);
        Assert.All(new[] { "127.0.0.1", "secret-of", "10.0.0", "169.254" }, s => Assert.DoesNotContain(s, result.Error!.Message, StringComparison.Ordinal));
    }

    // ---- what is sent and what comes back

    [Fact]
    public async Task Sends_method_headers_and_body_and_returns_status_headers_and_text()
    {
        var server = await _lab.ServeAsync(async context =>
        {
            context.Response.StatusCode = 201;
            context.Response.Headers["X-Reply"] = "yes";
            context.Response.ContentType = "application/json";
            await context.Response.WriteAsync("""{"ok":true}""");
        });

        var result = await _lab.RunAsync(RunnerLab.Request(
            $"http://localhost:{server.Port}/items?a=1", RequestMethod.PUT, RequestBodyType.Json, """{"a":"ä"}""", Plain("Accept", "application/json")));

        var received = Assert.Single(server.Requests);
        Assert.Equal(("PUT", "/items?a=1", """{"a":"ä"}"""), (received.Method, received.Path, received.Body));
        Assert.Equal(("application/json", "application/json", "Pingra/1.0"), (received.Headers["Accept"], received.Headers["Content-Type"], received.Headers["User-Agent"]));
        Assert.False(received.Headers.ContainsKey("traceparent"));
        Assert.Equal((201, "Created", """{"ok":true}""", false), (result.StatusCode, result.Reason, result.Body, result.Truncated));
        Assert.Equal(11, result.Size);
        Assert.Equal("application/json", result.ContentType);
        Assert.Contains(result.Headers, h => h.Name == "X-Reply" && h.Value == "yes");
        Assert.Null(result.Error);
        Assert.Empty(result.Redirects);
        Assert.NotNull(result.Timings.HeadersMs);
    }

    [Theory]
    [InlineData(RequestMethod.GET)]
    [InlineData(RequestMethod.POST)]
    [InlineData(RequestMethod.PUT)]
    [InlineData(RequestMethod.PATCH)]
    [InlineData(RequestMethod.DELETE)]
    [InlineData(RequestMethod.HEAD)]
    [InlineData(RequestMethod.OPTIONS)]
    public async Task Every_method_is_sent_as_it_is(RequestMethod method)
    {
        var server = await _lab.ServeAsync(context => context.Response.WriteAsync("x"));
        var result = await _lab.RunAsync(RunnerLab.Request($"http://localhost:{server.Port}/", method));
        Assert.Equal(method.ToString(), Assert.Single(server.Requests).Method);
        Assert.Equal(200, result.StatusCode);
        Assert.Equal(method is RequestMethod.HEAD ? null : "x", result.Body);
    }

    [Fact]
    public async Task Html_is_returned_as_the_text_it_is()
    {
        const string html = "<script>alert(1)</script><a href=\"javascript:x\">x</a>";
        var server = await _lab.ServeAsync(context =>
        {
            context.Response.ContentType = "text/html; charset=utf-8";
            return context.Response.WriteAsync(html);
        });
        var result = await _lab.RunAsync(RunnerLab.Request($"http://localhost:{server.Port}/"));
        Assert.Equal((html, (string?)null), (result.Body, result.BodyNotShown));
    }

    [Theory]
    [InlineData("image/png")]
    [InlineData("application/octet-stream")]
    [InlineData("application/pdf")]
    public async Task A_binary_answer_is_described_and_its_bytes_are_not_returned(string type)
    {
        var server = await _lab.ServeAsync(context =>
        {
            context.Response.ContentType = type;
            return context.Response.Body.WriteAsync(new byte[] { 0x89, 0x50, 0x4E, 0x47, 0, 1, 2, 3 }).AsTask();
        });
        var result = await _lab.RunAsync(RunnerLab.Request($"http://localhost:{server.Port}/"));
        Assert.Equal((200, (string?)null, "binary", 8L, type), (result.StatusCode, result.Body, result.BodyNotShown, result.Size, result.ContentType));
    }

    [Fact]
    public async Task Without_a_type_bytes_that_are_not_text_are_binary()
    {
        var server = await _lab.ServeAsync(context => context.Response.Body.WriteAsync(new byte[] { 0x41, 0, 0x42 }).AsTask());
        var result = await _lab.RunAsync(RunnerLab.Request($"http://localhost:{server.Port}/"));
        Assert.Equal(("binary", (string?)null), (result.BodyNotShown, result.Body));
    }

    // ---- limits

    [Fact]
    public async Task A_large_answer_is_read_only_up_to_the_limit_and_marked_truncated()
    {
        var server = await _lab.ServeAsync(async context =>
        {
            context.Response.ContentType = "text/plain";
            var block = Encoding.ASCII.GetBytes(new string('a', 16 * 1024));
            for (var i = 0; i < 64 && !context.RequestAborted.IsCancellationRequested; i++)
            {
                await context.Response.Body.WriteAsync(block, context.RequestAborted);
            }
        });

        var result = await _lab.RunAsync(RunnerLab.Request($"http://localhost:{server.Port}/"));

        Assert.Equal((200, true, (long)RunnerLab.ResponseLimit), (result.StatusCode, result.Truncated, result.Size));
        Assert.Equal(RunnerLab.ResponseLimit, result.Body!.Length);
    }

    [Fact]
    public async Task The_limit_applies_after_decompression()
    {
        var server = await _lab.ServeAsync(async context =>
        {
            using var compressed = new MemoryStream();
            await using (var gzip = new GZipStream(compressed, CompressionLevel.SmallestSize, leaveOpen: true))
            {
                await gzip.WriteAsync(new byte[8 * 1024 * 1024], context.RequestAborted); // 8 MB of zeros, a few KB compressed
            }

            context.Response.ContentType = "text/plain";
            context.Response.Headers.ContentEncoding = "gzip";
            await context.Response.Body.WriteAsync(compressed.ToArray(), context.RequestAborted);
        });

        var result = await _lab.RunAsync(RunnerLab.Request($"http://localhost:{server.Port}/"));

        Assert.Equal((true, (long)RunnerLab.ResponseLimit), (result.Truncated, result.Size));
        Assert.Contains("gzip", Assert.Single(server.Requests).Headers["Accept-Encoding"], StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_body_that_cannot_be_decompressed_is_a_decompression_failure()
    {
        var server = await _lab.ServeAsync(async context =>
        {
            context.Response.Headers.ContentEncoding = "gzip";
            await context.Response.Body.WriteAsync(Encoding.ASCII.GetBytes("not gzip at all"), context.RequestAborted);
        });
        AssertFailed(RunErrorCodes.DecompressionFailed, await _lab.RunAsync(RunnerLab.Request($"http://localhost:{server.Port}/")));
    }

    [Fact]
    public async Task No_answer_within_the_timeout_is_a_timeout_on_the_runners_clock()
    {
        var server = await _lab.ServeAsync(context => Task.Delay(Timeout.Infinite, context.RequestAborted));
        var running = _lab.RunAsync(RunnerLab.Request($"http://localhost:{server.Port}/"));
        await WaitForAsync(() => !server.Requests.IsEmpty);

        _lab.Time.Advance(TimeSpan.FromSeconds(19));
        await Task.Delay(50, TestContext.Current.CancellationToken);
        Assert.False(running.IsCompleted);
        _lab.Time.Advance(TimeSpan.FromSeconds(1));

        var result = await running;
        AssertFailed(RunErrorCodes.Timeout, result);
        Assert.Equal(20_000, result.Timings.TotalMs);
    }

    [Fact]
    public async Task Many_response_headers_are_cut_off_at_the_limit()
    {
        var server = await _lab.ServeAsync(context =>
        {
            for (var i = 0; i < 150; i++)
            {
                context.Response.Headers[$"X-H{i}"] = "v";
            }

            return Task.CompletedTask;
        });
        var result = await _lab.RunAsync(RunnerLab.Request($"http://localhost:{server.Port}/"));
        Assert.Equal((100, true), (result.Headers.Count, result.HeadersTruncated));
    }

    [Fact]
    public async Task Response_headers_above_32_KB_are_refused_as_too_large()
    {
        var server = await _lab.ServeAsync(context =>
        {
            context.Response.Headers["X-Big"] = new string('a', 40 * 1024);
            return Task.CompletedTask;
        });
        AssertFailed(RunErrorCodes.ResponseTooLarge, await _lab.RunAsync(RunnerLab.Request($"http://localhost:{server.Port}/")));
    }

    // ---- SSRF: addresses and ports

    [Theory]
    [InlineData("http://127.0.0.1:{port}/")]
    [InlineData("http://[::1]:{port}/")]
    [InlineData("http://internal.test:{port}/")]
    [InlineData("http://2130706433:{port}/")]
    [InlineData("http://0x7f.1:{port}/")]
    [InlineData("http://127.1:{port}/")]
    public async Task Loopback_in_any_spelling_and_names_that_resolve_to_it_are_blocked(string url)
    {
        var server = await _lab.ServeAsync(_ => Task.CompletedTask);
        AssertFailed(RunErrorCodes.BlockedAddress, await _lab.RunAsync(RunnerLab.Request(url.Replace("{port}", server.Port.ToString(System.Globalization.CultureInfo.InvariantCulture), StringComparison.Ordinal))));
        Assert.Empty(server.Requests);
        Assert.Empty(_lab.Connector.Attempts);
    }

    [Theory]
    [InlineData("10.1.2.3")]
    [InlineData("172.16.0.1")]
    [InlineData("192.168.1.1")]
    [InlineData("100.64.0.1")]
    [InlineData("0.0.0.0")]
    [InlineData("169.254.169.254")]
    [InlineData("100.100.100.200")]
    [InlineData("192.0.0.192")]
    [InlineData("fd00:ec2::254")]
    [InlineData("fe80::1")]
    [InlineData("::ffff:10.0.0.1")]
    public async Task Private_link_local_and_metadata_addresses_are_blocked_also_through_dns(string address)
    {
        _lab.Dns.Answer("inside.test", address);
        AssertFailed(RunErrorCodes.BlockedAddress, await _lab.RunAsync(RunnerLab.Request("http://inside.test/latest/meta-data/")));
        Assert.Empty(_lab.Connector.Attempts);
    }

    [Fact]
    public async Task Metadata_is_blocked_even_for_a_host_that_may_be_private()
    {
        await using var lab = new RunnerLab(new() { ["Checks:AllowedPrivateHosts:2"] = "meta.test" });
        lab.Dns.Answer("meta.test", "169.254.169.254");
        AssertFailed(RunErrorCodes.BlockedAddress, await lab.RunAsync(RunnerLab.Request("http://meta.test/")));
        Assert.Empty(lab.Connector.Attempts);
    }

    [Theory]
    [InlineData(22)]
    [InlineData(25)]
    [InlineData(5432)]
    [InlineData(6379)]
    public async Task Ports_of_other_services_are_blocked_before_dns_is_asked(int port)
    {
        AssertFailed(RunErrorCodes.BlockedPort, await _lab.RunAsync(RunnerLab.Request($"http://public.test:{port}/")));
        Assert.Empty(_lab.Dns.Questions);
        Assert.Empty(_lab.Connector.Attempts);
    }

    [Fact]
    public async Task Dns_rebinding_has_no_effect_because_the_checked_address_is_the_one_connected()
    {
        // The first answer is public, every later one points inside.
        _lab.Dns.Answer("rebind.test", "93.184.216.34").Answer("rebind.test", "127.0.0.1");

        var result = await _lab.RunAsync(RunnerLab.Request("http://rebind.test/"));

        AssertFailed(RunErrorCodes.ConnectionRefused, result); // the public address does not answer in this lab
        Assert.Equal(["rebind.test"], _lab.Dns.Questions);
        Assert.Equal(["93.184.216.34:80"], _lab.Connector.Attempts.Select(a => a.ToString()));
    }

    [Fact]
    public async Task An_unknown_name_is_a_dns_failure()
    {
        AssertFailed(RunErrorCodes.DnsFailed, await _lab.RunAsync(RunnerLab.Request("http://nowhere.test/")));
    }

    [Fact]
    public async Task A_tls_failure_is_reported_as_such()
    {
        var server = await _lab.ServeAsync(context => context.Response.WriteAsync("plain http"));
        AssertFailed(RunErrorCodes.TlsError, await _lab.RunAsync(RunnerLab.Request($"https://localhost:{server.Port}/")));
    }

    // ---- redirects

    [Fact]
    public async Task Redirects_are_followed_and_every_hop_is_reported()
    {
        var server = await _lab.ServeAsync(context => context.Request.Path.Value switch
        {
            "/a" => Redirect(301, "/b")(context),
            "/b" => Redirect(302, "/c?x=1")(context),
            _ => context.Response.WriteAsync("end"),
        });

        var result = await _lab.RunAsync(RunnerLab.Request($"http://localhost:{server.Port}/a"));

        Assert.Equal((200, "end"), (result.StatusCode, result.Body));
        Assert.Equal(
            [(301, $"http://localhost:{server.Port}/b"), (302, $"http://localhost:{server.Port}/c?x=1")],
            result.Redirects.Select(h => (h.StatusCode, h.Location)));
    }

    [Fact]
    public async Task Every_hop_passes_the_guard_again_so_a_redirect_into_the_network_is_blocked()
    {
        var target = await _lab.ServeAsync(context => context.Response.WriteAsync("internal"));
        var server = await _lab.ServeAsync(Redirect(302, $"http://127.0.0.1:{target.Port}/admin"));

        var result = await _lab.RunAsync(RunnerLab.Request($"http://localhost:{server.Port}/"));

        AssertFailed(RunErrorCodes.BlockedAddress, result);
        Assert.Equal((302, $"http://127.0.0.1:{target.Port}/admin"), (result.Redirects.Single().StatusCode, result.Redirects.Single().Location));
        Assert.Empty(target.Requests);
    }

    [Fact]
    public async Task A_redirect_to_a_metadata_name_is_blocked()
    {
        _lab.Dns.Answer("metadata.test", "169.254.169.254");
        var server = await _lab.ServeAsync(Redirect(307, "http://metadata.test/latest/meta-data/iam"));
        AssertFailed(RunErrorCodes.BlockedAddress, await _lab.RunAsync(RunnerLab.Request($"http://localhost:{server.Port}/")));
    }

    [Theory]
    [InlineData("file:///etc/passwd")]
    [InlineData("ftp://example.com/")]
    [InlineData("gopher://localhost:6379/_INFO")]
    [InlineData("http://user:pw@other.test/")]
    public async Task A_redirect_to_another_scheme_or_with_credentials_is_blocked(string location)
    {
        var server = await _lab.ServeAsync(Redirect(302, location));
        AssertFailed(RunErrorCodes.RedirectBlocked, await _lab.RunAsync(RunnerLab.Request($"http://localhost:{server.Port}/")));
        Assert.Single(server.Requests);
    }

    [Fact]
    public async Task A_redirect_to_another_origin_gets_no_secrets_and_they_do_not_come_back()
    {
        var other = await _lab.ServeAsync(context => context.Request.Path == "/back"
            ? Redirect(302, $"http://localhost:{context.Request.Host.Port}/end")(context)
            : context.Response.WriteAsync("other"));
        var first = await _lab.ServeAsync(context => context.Request.Path == "/end"
            ? context.Response.WriteAsync("end")
            : Redirect(302, $"http://other.test:{other.Port}/hop")(context));

        var result = await _lab.RunAsync(RunnerLab.Request(
            $"http://localhost:{first.Port}/",
            headers: [Secret("Authorization"), Plain("Cookie", "sid=1"), Plain("X-Api-Key", "k"), Secret("X-Custom"), Plain("Accept", "text/plain")]));

        var received = Assert.Single(other.Requests);
        Assert.Equal("text/plain", received.Headers["Accept"]);
        Assert.All(new[] { "Authorization", "Cookie", "X-Api-Key", "X-Custom" }, h => Assert.False(received.Headers.ContainsKey(h), h));
        Assert.Equal("other", result.Body);
    }

    [Fact]
    public async Task Secrets_do_not_return_when_the_chain_comes_back_to_the_first_origin()
    {
        var first = await _lab.ServeAsync(context => context.Request.Path == "/end"
            ? context.Response.WriteAsync("end")
            : Task.CompletedTask);
        var other = await _lab.ServeAsync(Redirect(302, $"http://localhost:{first.Port}/end"));
        var start = await _lab.ServeAsync(Redirect(302, $"http://other.test:{other.Port}/"));

        await _lab.RunAsync(RunnerLab.Request($"http://localhost:{start.Port}/", headers: [Secret("Authorization")]));

        Assert.False(Assert.Single(first.Requests).Headers.ContainsKey("Authorization"));
    }

    [Fact]
    public async Task A_307_with_a_body_to_another_origin_is_refused_and_the_body_never_leaves()
    {
        var other = await _lab.ServeAsync(_ => Task.CompletedTask);
        var server = await _lab.ServeAsync(Redirect(307, $"http://other.test:{other.Port}/"));

        var result = await _lab.RunAsync(RunnerLab.Request($"http://localhost:{server.Port}/", RequestMethod.POST, RequestBodyType.Text, "the body"));

        AssertFailed(RunErrorCodes.RedirectBlocked, result);
        Assert.Empty(other.Requests);
    }

    [Fact]
    public async Task More_redirects_than_allowed_stop_the_run()
    {
        await using var lab = new RunnerLab(new() { ["RequestRunner:MaxRedirects"] = "2" });
        var server = await lab.ServeAsync(context => Redirect(302, $"/{context.Request.Path.Value!.Length}")(context));

        var result = await lab.RunAsync(RunnerLab.Request($"http://localhost:{server.Port}/"));

        AssertFailed(RunErrorCodes.TooManyRedirects, result);
        Assert.Equal(3, result.Redirects.Count);
        Assert.Equal(3, server.Requests.Count);
    }

    private static async Task WaitForAsync(Func<bool> condition)
    {
        for (var i = 0; i < 500 && !condition(); i++)
        {
            await Task.Delay(10, TestContext.Current.CancellationToken);
        }

        Assert.True(condition());
    }
}
