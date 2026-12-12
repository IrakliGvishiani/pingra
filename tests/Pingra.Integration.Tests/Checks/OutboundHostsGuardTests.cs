using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Hosting;
using Pingra.Infrastructure.Checks;
using Pingra.Integration.Tests.Fixtures;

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
        // Every other setting is valid, so only the private host can stop the process; the whole sentence is compared.
        var settings = HostProcess.ValidProductionSettings();
        settings["Checks__AllowedPrivateHosts__0"] = "localhost";

        var run = await HostProcess.RunAsync(project, settings, TimeSpan.FromSeconds(60));

        Assert.True(run.ExitCode is not null, $"{project} kept running with localhost allowed:\n{run.Output}");
        Assert.NotEqual(0, run.ExitCode);
        var refusal = "Refusing to start in environment Production: Checks:AllowedPrivateHosts must not contain \"localhost\". "
            + "Only exact host names are possible, and outside Development only \"demo-target\".";
        Assert.True(run.Output.Contains(refusal, StringComparison.Ordinal), $"Expected the refusal, got:\n{run.Output}");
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
