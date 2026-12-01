using Microsoft.Extensions.Configuration;
using Npgsql;
using StackExchange.Redis;

namespace Pingra.Integration.Tests.Api;

/// <summary>
/// docker-compose.yml binds every port to 127.0.0.1 (IPv4) only. "localhost" resolves to ::1 first
/// on Windows, and StackExchange.Redis then never reaches Redis (regression found in phase 0).
/// </summary>
public sealed class DevelopmentConfigurationTests
{
    private static IConfiguration Load(string project) => new ConfigurationBuilder()
        .SetBasePath(Path.Combine(RepositoryRoot(), "src", project))
        .AddJsonFile("appsettings.json")
        .AddJsonFile("appsettings.Development.json")
        .Build();

    [Fact]
    public void Api_development_settings_target_the_IPv4_loopback_that_compose_binds()
    {
        var config = Load("Pingra.Api");

        var database = new NpgsqlConnectionStringBuilder(config["Database:ConnectionString"]);
        var redis = ConfigurationOptions.Parse(config["Redis:ConnectionString"]!);

        Assert.Equal("127.0.0.1", database.Host);
        Assert.Equal(5433, database.Port);
        Assert.All(redis.EndPoints, endpoint => Assert.Equal("127.0.0.1:6380", Format(endpoint)));
    }

    [Theory]
    [InlineData("api")]
    [InlineData("worker")]
    public void Compose_passes_the_encryption_keys_to_the_api_and_the_worker(string service)
    {
        var compose = File.ReadAllText(Path.Combine(RepositoryRoot(), "docker-compose.yml")).ReplaceLineEndings("\n");
        var block = compose.Split($"\n  {service}:\n")[1].Split("\n\n")[0];

        // Without a value: they come from the environment or .env, and are not set at all when they are missing there.
        Assert.Contains("\n      Secrets__Encryption__ActiveKeyId:\n", block, StringComparison.Ordinal);
        Assert.Contains("\n      Secrets__Encryption__Keys__k1:\n", block, StringComparison.Ordinal);
        Assert.Contains("\n      Secrets__Encryption__Keys__k2:\n", block, StringComparison.Ordinal);
    }

    [Fact]
    public void In_compose_the_worker_reaches_no_private_host_but_the_demo_target()
    {
        var compose = File.ReadAllText(Path.Combine(RepositoryRoot(), "docker-compose.yml")).ReplaceLineEndings("\n");
        var block = compose.Split("\n  worker:\n")[1].Split("\n\n")[0];
        var development = Load("Pingra.Worker").GetSection("Checks:AllowedPrivateHosts").Get<string[]>()!;

        // Every entry of the Development settings is overwritten, so localhost of the container is not open.
        var entries = block.Split('\n').Where(l => l.Contains("Checks__AllowedPrivateHosts__", StringComparison.Ordinal)).Select(l => l.Trim());
        Assert.Equal(development.Select((_, i) => $"Checks__AllowedPrivateHosts__{i}: demo-target"), entries);
    }

    /// <summary>The Worker sends alerts by email. Without these settings it does not start.</summary>
    [Fact]
    public void The_worker_sends_email_like_the_api()
    {
        var (api, worker) = (Load("Pingra.Api"), Load("Pingra.Worker"));
        Assert.All(
            new[] { "Email:Host", "Email:Port", "Email:Security", "Email:FromAddress", "Email:FromName", "Web:BaseUrl" },
            key => Assert.Equal(api[key], worker[key]));
        Assert.Equal("127.0.0.1", worker["Email:Host"]);

        var compose = File.ReadAllText(Path.Combine(RepositoryRoot(), "docker-compose.yml")).ReplaceLineEndings("\n");
        string[] Settings(string service) => [.. compose.Split($"\n  {service}:\n")[1].Split("\n\n")[0].Split('\n')
            .Select(l => l.Trim()).Where(l => l.StartsWith("Email__", StringComparison.Ordinal) || l.StartsWith("Web__", StringComparison.Ordinal)).Order(StringComparer.Ordinal)];
        Assert.Equal(5, Settings("worker").Length);
        Assert.Equal(Settings("api"), Settings("worker"));
    }

    private static string Format(System.Net.EndPoint endpoint) => endpoint switch
    {
        System.Net.DnsEndPoint dns => $"{dns.Host}:{dns.Port}",
        System.Net.IPEndPoint ip => $"{ip.Address}:{ip.Port}",
        _ => endpoint.ToString()!,
    };

    private static string RepositoryRoot()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null && !File.Exists(Path.Combine(dir.FullName, "Pingra.sln")))
        {
            dir = dir.Parent;
        }

        return dir?.FullName ?? throw new InvalidOperationException("Repository root (Pingra.sln) not found.");
    }
}
