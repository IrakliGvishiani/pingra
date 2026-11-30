using System.Collections.Concurrent;
using System.Net;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Pingra.Application.Checks;
using Pingra.Domain.Checks;
using Pingra.Domain.Monitors;
using Pingra.Infrastructure.Checks;

namespace Pingra.Integration.Tests.Checks;

/// <summary>A request as a test server received it.</summary>
public sealed record Received(string Method, string Path, string Body, IReadOnlyDictionary<string, string> Headers);

/// <summary>A Kestrel server on a random port of 127.0.0.1.</summary>
public sealed class TestServer : IAsyncDisposable
{
    private readonly WebApplication _app;

    private TestServer(WebApplication app) => _app = app;

    public ConcurrentQueue<Received> Requests { get; } = new();

    public int Port => new Uri(_app.Urls.Single()).Port;

    public static async Task<TestServer> StartAsync(RequestDelegate handler, X509Certificate2? certificate = null)
    {
        var builder = WebApplication.CreateSlimBuilder();
        builder.Logging.ClearProviders();
        builder.WebHost.ConfigureKestrel(kestrel =>
        {
            kestrel.Limits.MaxResponseBufferSize = null;
            kestrel.Listen(IPAddress.Loopback, 0, listen =>
            {
                if (certificate is not null)
                {
                    listen.UseHttps(certificate);
                }
            });
        });
        var app = builder.Build();
        var server = new TestServer(app);
        app.Run(async context =>
        {
            using var reader = new StreamReader(context.Request.Body);
            server.Requests.Enqueue(new Received(
                context.Request.Method,
                context.Request.Path + context.Request.QueryString,
                await reader.ReadToEndAsync(),
                context.Request.Headers.ToDictionary(h => h.Key, h => h.Value.ToString(), StringComparer.OrdinalIgnoreCase)));
            await handler(context);
        });
        await app.StartAsync();
        return server;
    }

    public async ValueTask DisposeAsync()
    {
        using var now = new CancellationTokenSource(TimeSpan.Zero);
        await _app.StopAsync(now.Token);
        await _app.DisposeAsync();
    }
}

/// <summary>Answers what the test says, one answer after the other; the last one stays.</summary>
public sealed class FakeDnsResolver : IDnsResolver
{
    private readonly ConcurrentDictionary<string, ConcurrentQueue<string[]>> _answers = new(StringComparer.Ordinal);

    public ConcurrentQueue<string> Questions { get; } = new();

    public FakeDnsResolver Answer(string host, params string[] addresses)
    {
        _answers.GetOrAdd(host, _ => new()).Enqueue(addresses);
        return this;
    }

    public Task<IReadOnlyList<IPAddress>> ResolveAsync(string host, CancellationToken ct)
    {
        Questions.Enqueue(host);
        if (!_answers.TryGetValue(host, out var answers) || !answers.TryPeek(out var answer))
        {
            return Task.FromResult<IReadOnlyList<IPAddress>>([]);
        }

        if (answers.Count > 1)
        {
            answers.TryDequeue(out _);
        }

        return Task.FromResult<IReadOnlyList<IPAddress>>([.. answer.Select(IPAddress.Parse)]);
    }
}

/// <summary>Records every attempt. Only loopback is really connected, so no test can reach the internet.</summary>
public sealed class RecordingConnector : IEndpointConnector
{
    public ConcurrentQueue<IPEndPoint> Attempts { get; } = new();

    /// <summary>An address that never answers.</summary>
    public IPAddress? Silent { get; set; }

    public async Task<Stream> ConnectAsync(IPEndPoint endpoint, CancellationToken ct)
    {
        Attempts.Enqueue(endpoint);
        if (endpoint.Address.Equals(Silent))
        {
            await Task.Delay(Timeout.Infinite, ct);
        }

        if (!IPAddress.IsLoopback(endpoint.Address))
        {
            throw new SocketException((int)SocketError.HostUnreachable);
        }

        var socket = new Socket(endpoint.AddressFamily, SocketType.Stream, ProtocolType.Tcp);
        try
        {
            await socket.ConnectAsync(endpoint, ct);
            return new NetworkStream(socket, ownsSocket: true);
        }
        catch
        {
            socket.Dispose();
            throw;
        }
    }
}

/// <summary>The real executor with a fake DNS. "localhost" and "other.test" are allowed to be local, nothing else is.</summary>
public sealed class CheckLab : IAsyncDisposable
{
    private readonly ServiceProvider _services;
    private readonly List<TestServer> _servers = [];

    public CheckLab(Dictionary<string, string?>? settings = null)
    {
        var configuration = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["Checks:AllowedPrivateHosts:0"] = "localhost",
            ["Checks:AllowedPrivateHosts:1"] = "other.test",
        }).AddInMemoryCollection(settings ?? []).Build();
        Dns.Answer("localhost", "127.0.0.1").Answer("other.test", "127.0.0.1").Answer("internal.test", "127.0.0.1");
        _services = new ServiceCollection()
            .AddSingleton<IDnsResolver>(Dns)
            .AddSingleton<IEndpointConnector>(Connector)
            .AddLogging()
            .AddPingraChecks(configuration)
            .BuildServiceProvider();
    }

    public FakeDnsResolver Dns { get; } = new();

    public RecordingConnector Connector { get; } = new();

    public ICheckExecutor Executor => _services.GetRequiredService<ICheckExecutor>();

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    public async Task<TestServer> ServeAsync(RequestDelegate handler, X509Certificate2? certificate = null)
    {
        var server = await TestServer.StartAsync(handler, certificate);
        _servers.Add(server);
        return server;
    }

    /// <summary>Everything ends with 200 "ok", except what the handler does.</summary>
    public Task<TestServer> ServeAsync(Dictionary<string, RequestDelegate> paths) => ServeAsync(context =>
        paths.TryGetValue(context.Request.Path, out var handler) ? handler(context) : context.Response.WriteAsync("ok"));

    public static RequestDelegate Redirect(int status, string location) => context =>
    {
        context.Response.StatusCode = status;
        context.Response.Headers.Location = location;
        return Task.CompletedTask;
    };

    public static CheckRequest Request(
        string url,
        MonitorMethod method = MonitorMethod.GET,
        string status = "200-299",
        string? contains = null,
        string? body = null,
        double seconds = 10,
        params CheckHeader[] headers) => new(
            MonitorUrl.Parse(url, "url", []) ?? throw new ArgumentException($"Not a URL: {url}", nameof(url)),
            method,
            headers,
            body,
            new CheckExpectations(method, ExpectedStatus.FromStorage(status), null, contains),
            TimeSpan.FromSeconds(seconds));

    public Task<CheckExchange> SendAsync(CheckRequest request) => Executor.ExecuteAsync(request, Ct);

    public CheckOutcome Evaluate(CheckRequest request, CheckExchange exchange) =>
        _services.GetRequiredService<CheckEvaluator>().Evaluate(request.Expectations, exchange.Observation!);

    public static X509Certificate2 SelfSigned(string name)
    {
        using var key = RSA.Create(2048);
        var request = new CertificateRequest($"CN={name}", key, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
        var names = new SubjectAlternativeNameBuilder();
        names.AddDnsName(name);
        request.CertificateExtensions.Add(names.Build());
        var now = DateTimeOffset.UtcNow;
        using var certificate = request.CreateSelfSigned(now.AddDays(-1), now.AddDays(1));
        return X509CertificateLoader.LoadPkcs12(certificate.Export(X509ContentType.Pfx), null);
    }

    public async ValueTask DisposeAsync()
    {
        await _services.DisposeAsync();
        foreach (var server in _servers)
        {
            await server.DisposeAsync();
        }
    }
}
