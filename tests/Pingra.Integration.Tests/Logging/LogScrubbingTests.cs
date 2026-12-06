using System.Net;
using System.Net.Http.Headers;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Pingra.Infrastructure.Logging;
using Pingra.Integration.Tests.Fixtures;
using Serilog;
using Serilog.Core;
using Serilog.Events;

namespace Pingra.Integration.Tests.Logging;

/// <summary>Keeps every event in memory, rendered with its properties, so a test can search all of it.</summary>
public sealed class CollectingSink : ILogEventSink
{
    private readonly List<LogEvent> _events = [];

    public void Emit(LogEvent logEvent)
    {
        lock (_events)
        {
            _events.Add(logEvent);
        }
    }

    public string Everything()
    {
        lock (_events)
        {
            return string.Join(
                '\n',
                _events.Select(e => e.RenderMessage() + " " + string.Join(' ', e.Properties.Select(p => $"{p.Key}={p.Value}"))));
        }
    }
}

public sealed class SecretScrubberTests
{
    // Assembled from parts, so that the secret check does not see a whole key in the source.
    private static readonly string _key = "pgr_" + "0123456789abcdef" + "_" + new string('a', 32) + new string('b', 32);
    private static readonly string _jwt = "eyJ" + "hbGciOiJIUzI1NiJ9" + ".eyJ" + "zdWIiOiIxMjM0NTY3ODkwIn0" + "." + "c2lnbmF0dXJlLXBhcnQtb25l";

    private static (Serilog.ILogger Logger, CollectingSink Sink) Create()
    {
        var sink = new CollectingSink();
        return (new LoggerConfiguration().Enrich.With<SecretScrubber>().WriteTo.Sink(sink).CreateLogger(), sink);
    }

    [Fact]
    public void A_key_in_a_property_keeps_only_its_prefix()
    {
        var (logger, sink) = Create();

        logger.Information("Called with {Value}", $"Bearer {_key}");

        Assert.DoesNotContain(new string('a', 32), sink.Everything(), StringComparison.Ordinal);
        Assert.Contains("pgr_0123456789abcdef_[redacted]", sink.Everything(), StringComparison.Ordinal);
    }

    [Fact]
    public void Access_tokens_are_removed()
    {
        var (logger, sink) = Create();

        logger.Information("Token {Value}", _jwt);

        Assert.DoesNotContain("c2lnbmF0dXJl", sink.Everything(), StringComparison.Ordinal);
        Assert.Contains("[redacted-jwt]", sink.Everything(), StringComparison.Ordinal);
    }

    [Fact]
    public void Secrets_inside_structures_lists_and_dictionaries_are_found()
    {
        var (logger, sink) = Create();

        logger.Information(
            "{@Request} {@Values} {@Map}",
            new { Header = _key, Nested = new { Token = _jwt } },
            new[] { "ok", _key },
            new Dictionary<string, string> { ["key"] = _key });

        Assert.DoesNotContain(new string('b', 32), sink.Everything(), StringComparison.Ordinal);
        Assert.DoesNotContain("c2lnbmF0dXJl", sink.Everything(), StringComparison.Ordinal);
    }

    [Fact]
    public void Ordinary_values_are_left_alone()
    {
        var (logger, sink) = Create();

        logger.Information("{Path} {Count} {Prefix}", "/api/v1/organizations", 3, "pgr_0123456789abcdef");

        Assert.Contains("/api/v1/organizations", sink.Everything(), StringComparison.Ordinal);
        Assert.Contains("pgr_0123456789abcdef", sink.Everything(), StringComparison.Ordinal);
        Assert.DoesNotContain("redacted", sink.Everything(), StringComparison.Ordinal);
    }

    [Fact]
    public void Plain_text_is_redacted_the_same_way()
    {
        Assert.Equal("before pgr_0123456789abcdef_[redacted] after", SecretScrubber.Redact("before pgr_0123456789abcdef_" + "SECRETSECRETSECRETSECRET after"));
        Assert.Equal("no secret here", SecretScrubber.Redact("no secret here"));
    }
}

/// <summary>The Worker has no request pipeline to test end to end; its logger is built the same way.</summary>
public sealed class WorkerLogScrubbingTests
{
    [Theory]
    [InlineData("Pingra.Api")]
    [InlineData("Pingra.Worker")]
    public void Both_hosts_add_the_scrubber_to_their_logger(string host)
    {
        var root = new DirectoryInfo(AppContext.BaseDirectory);
        while (!File.Exists(Path.Combine(root.FullName, "Pingra.sln")))
        {
            root = root.Parent!;
        }

        var program = File.ReadAllText(Path.Combine(root.FullName, "src", host, "Program.cs"));
        Assert.Contains(".Enrich.With<Pingra.Infrastructure.Logging.SecretScrubber>()", program, StringComparison.Ordinal);
    }
}

/// <summary>The hosts' real logging pipeline, with a collecting sink added through services.</summary>
[Collection(ApiCollection.Name)]
public sealed class ApiLogScrubbingTests(ApiFixture fixture)
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task The_api_scrubs_keys_from_everything_it_logs()
    {
        var sink = new CollectingSink();
        await using var factory = await fixture.CreateFactoryAsync(configureServices: s => s.AddSingleton<ILogEventSink>(sink));
        var key = "pgr_" + "0123456789abcdef" + "_" + new string('c', 64);

        factory.Services.GetRequiredService<ILogger<ApiLogScrubbingTests>>().LogWarning("Somebody sent {Key}", key);
        using var client = factory.CreateClient();
        using var request = new HttpRequestMessage(HttpMethod.Get, $"/api/v1/organizations/{Guid.NewGuid()}/monitors");
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", key);
        var response = await client.SendAsync(request, Ct);

        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
        Assert.Contains("Somebody sent \"pgr_0123456789abcdef_[redacted]\"", sink.Everything(), StringComparison.Ordinal);
        Assert.DoesNotContain(new string('c', 64), sink.Everything(), StringComparison.Ordinal);
    }
}
