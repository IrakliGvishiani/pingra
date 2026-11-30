using System.Diagnostics;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Hosting;
using Pingra.Infrastructure.Checks;

namespace Pingra.Integration.Tests.Checks;

/// <summary>Needs no container: the guard runs before anything connects.</summary>
public sealed class OutboundHostsGuardTests
{
    private static Exception? Start(string environment, params string[] hosts)
    {
        var builder = Host.CreateEmptyApplicationBuilder(new HostApplicationBuilderSettings { EnvironmentName = environment });
        builder.Configuration.AddInMemoryCollection(
            hosts.Select((h, i) => KeyValuePair.Create($"Checks:AllowedPrivateHosts:{i}", (string?)h)));
        builder.Services.AddPingraCheckOptions(builder.Configuration);
        using var host = builder.Build();
        return Record.Exception(host.EnsureSafeOutboundHosts);
    }

    [Theory]
    [InlineData("Development", "localhost", true)]
    [InlineData("Development", "demo-target", true)]
    [InlineData("Development", "any.host-name.test", true)]
    [InlineData("Production", "demo-target", true)]
    [InlineData("Staging", "demo-target", true)]
    [InlineData("Production", "localhost", false)]
    [InlineData("Staging", "localhost", false)]
    [InlineData("Production", "DEMO-TARGET", false)]
    [InlineData("Production", "demo-target.example.com", false)]
    [InlineData("Development", "*", false)]
    [InlineData("Development", "*.local", false)]
    [InlineData("Development", "127.0.0.1", false)]
    [InlineData("Development", "::1", false)]
    [InlineData("Development", "[::1]", false)]
    [InlineData("Development", "2130706433", false)]
    [InlineData("Development", "0x7f000001", false)]
    [InlineData("Development", "127.1", false)]
    [InlineData("Development", "127.0.0.1.", false)]
    [InlineData("Development", "localhost.", false)]
    [InlineData("Development", "localhost:80", false)]
    [InlineData("Development", "http://localhost", false)]
    [InlineData("Development", "10.0.0.0/8", false)]
    [InlineData("Development", " localhost", false)]
    [InlineData("Development", "", false)]
    public void Only_exact_names_and_outside_Development_only_the_demo_target(string environment, string host, bool starts)
    {
        var error = Start(environment, host);
        Assert.Equal(starts, error is null);
        Assert.True(starts || error!.Message.Contains("Checks:AllowedPrivateHosts", StringComparison.Ordinal));
    }

    [Fact]
    public void One_wrong_entry_is_enough() => Assert.NotNull(Start("Production", "demo-target", "localhost"));

    [Fact]
    public void The_settings_of_compose_are_allowed_in_production() => Assert.Null(Start("Production", "demo-target", "demo-target"));

    [Fact]
    public void Nothing_is_allowed_by_default() => Assert.Null(Start("Production"));

    [Theory]
    [InlineData("Pingra.Api")]
    [InlineData("Pingra.Worker")]
    public void Development_settings_open_the_demo_hosts_only(string project)
    {
        var configuration = new ConfigurationBuilder()
            .SetBasePath(Path.Combine(Root(), "src", project))
            .AddJsonFile("appsettings.json").AddJsonFile("appsettings.Development.json").Build();
        Assert.Equal(["localhost", "demo-target"], configuration.GetSection("Checks:AllowedPrivateHosts").Get<string[]>()!);
        var production = new ConfigurationBuilder()
            .SetBasePath(Path.Combine(Root(), "src", project)).AddJsonFile("appsettings.json").Build();
        Assert.Null(production.GetSection("Checks:AllowedPrivateHosts").Get<string[]>());
    }

    [Theory]
    [InlineData("Pingra.Api")]
    [InlineData("Pingra.Worker")]
    public async Task The_real_process_refuses_to_start(string project)
    {
        var target = new DirectoryInfo(AppContext.BaseDirectory.TrimEnd(Path.DirectorySeparatorChar));
        var start = new ProcessStartInfo("dotnet")
        {
            RedirectStandardError = true,
            RedirectStandardOutput = true,
            UseShellExecute = false,
            WorkingDirectory = Path.Combine(Root(), "src", project),
        };
        start.ArgumentList.Add(Path.Combine(Root(), "src", project, "bin", target.Parent!.Name, target.Name, $"{project}.dll"));
        foreach (var (name, value) in new Dictionary<string, string>
        {
            ["DOTNET_ENVIRONMENT"] = "Production",
            ["ASPNETCORE_ENVIRONMENT"] = "Production",
            ["ASPNETCORE_URLS"] = "http://127.0.0.1:0",
            ["Database__ConnectionString"] = "Host=127.0.0.1;Port=1",
            ["Redis__ConnectionString"] = "127.0.0.1:1",
            ["Jwt__SigningKey"] = Guid.NewGuid().ToString("N") + Guid.NewGuid().ToString("N"),
            ["Email__Host"] = "127.0.0.1",
            ["Email__FromAddress"] = "no-reply@pingra.localhost",
            ["Secrets__Encryption__ActiveKeyId"] = "k1",
            ["Secrets__Encryption__Keys__k1"] = Convert.ToBase64String(System.Security.Cryptography.RandomNumberGenerator.GetBytes(32)),
            ["Checks__AllowedPrivateHosts__0"] = "localhost",
        })
        {
            start.Environment[name] = value;
        }

        using var process = Process.Start(start)!;
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
        timeout.CancelAfter(TimeSpan.FromSeconds(30));
        try
        {
            var output = process.StandardOutput.ReadToEndAsync(timeout.Token);
            var error = await process.StandardError.ReadToEndAsync(timeout.Token);
            await process.WaitForExitAsync(timeout.Token);
            Assert.NotEqual(0, process.ExitCode);
            Assert.Contains("Checks:AllowedPrivateHosts must not contain \"localhost\"", error + await output, StringComparison.Ordinal);
        }
        finally
        {
            if (!process.HasExited)
            {
                process.Kill();
            }
        }
    }

    private static string Root()
    {
        var root = new DirectoryInfo(AppContext.BaseDirectory);
        while (!File.Exists(Path.Combine(root.FullName, "Pingra.sln")))
        {
            root = root.Parent ?? throw new InvalidOperationException("Repository root not found.");
        }

        return root.FullName;
    }
}
