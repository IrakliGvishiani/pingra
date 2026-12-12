using System.Diagnostics;
using System.Net;
using System.Net.Sockets;
using System.Security.Cryptography;

namespace Pingra.Integration.Tests.Fixtures;

/// <summary>The outcome of a host process: its exit code (null when it was still running and had to be killed) and all it wrote.</summary>
public sealed record HostRun(int? ExitCode, string Output);

/// <summary>
/// Starts the real API or Worker as a process, the way a deployment does: from its own build output (its appsettings.json, as
/// /app in the image), with an environment that contains only what the test sets. Nothing comes from the machine: neither the
/// variables of the test process nor whichever appsettings.json the test folder happens to hold (the folder mixes all hosts).
/// </summary>
public static class HostProcess
{
    /// <summary>Variables a host reads; inherited values are removed so that only the test decides them.</summary>
    private static readonly string[] _hostPrefixes =
    [
        "DOTNET_ENVIRONMENT", "ASPNETCORE_", "ConnectionStrings__", "Database__", "Redis__", "Jwt__", "Auth__", "Email__", "Web__",
        "Secrets__", "Checks__", "Alerts__", "Worker__", "PublicStatus__", "RateLimiting__", "ReverseProxy__", "Management__",
        "Health__", "Telemetry__", "Serilog__", "Logging__",
    ];

    /// <summary>
    /// Every setting the hosts need in Production, with real-looking values and no placeholder, so that a test changes exactly
    /// one of them and nothing else can make the host stop. Nothing listens on the addresses.
    /// </summary>
    public static Dictionary<string, string?> ValidProductionSettings() => new()
    {
        ["DOTNET_ENVIRONMENT"] = "Production",
        ["ASPNETCORE_ENVIRONMENT"] = "Production",
        ["ASPNETCORE_URLS"] = $"http://127.0.0.1:{FreePort()}",
        ["Management__Port"] = FreePort().ToString(System.Globalization.CultureInfo.InvariantCulture),
        ["Database__ConnectionString"] = new Npgsql.NpgsqlConnectionStringBuilder
        {
            Host = "127.0.0.1", Port = 1, Username = "pingra_app_user", Password = RandomText(),
        }.ConnectionString,
        ["Redis__ConnectionString"] = "127.0.0.1:1",
        ["Jwt__SigningKey"] = RandomText(),
        ["Email__Host"] = "127.0.0.1",
        ["Email__FromAddress"] = "no-reply@pingra.localhost",
        ["Secrets__Encryption__ActiveKeyId"] = "k1",
        ["Secrets__Encryption__Keys__k1"] = Convert.ToBase64String(RandomNumberGenerator.GetBytes(32)),
    };

    /// <summary>Runs the host until it exits, or kills it after <paramref name="timeout"/> (then the exit code is null).</summary>
    public static async Task<HostRun> RunAsync(string project, IReadOnlyDictionary<string, string?> settings, TimeSpan timeout)
    {
        var output = OutputDirectory(project);
        var start = new ProcessStartInfo("dotnet")
        {
            RedirectStandardError = true,
            RedirectStandardOutput = true,
            UseShellExecute = false,
            WorkingDirectory = output,
        };
        start.ArgumentList.Add(Path.Combine(output, $"{project}.dll"));
        foreach (var name in start.Environment.Keys.Where(IsHostVariable).ToList())
        {
            start.Environment.Remove(name);
        }

        foreach (var (name, value) in settings)
        {
            start.Environment[name] = value;
        }

        using var process = Process.Start(start)!;
        var stdout = process.StandardOutput.ReadToEndAsync(CancellationToken.None);
        var stderr = process.StandardError.ReadToEndAsync(CancellationToken.None);
        using var limit = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
        limit.CancelAfter(timeout);
        int? exitCode;
        try
        {
            await process.WaitForExitAsync(limit.Token);
            exitCode = process.ExitCode;
        }
        catch (OperationCanceledException)
        {
            process.Kill(entireProcessTree: true);
            await process.WaitForExitAsync(CancellationToken.None);
            exitCode = null;
        }

        return new HostRun(exitCode, await stderr + await stdout);
    }

    private static bool IsHostVariable(string name) =>
        _hostPrefixes.Any(prefix => name.StartsWith(prefix, StringComparison.OrdinalIgnoreCase));

    /// <summary>The build output of a host next to this test build (same configuration and target framework).</summary>
    private static string OutputDirectory(string project)
    {
        var target = new DirectoryInfo(AppContext.BaseDirectory.TrimEnd(Path.DirectorySeparatorChar));
        var root = target;
        while (!File.Exists(Path.Combine(root.FullName, "Pingra.sln")))
        {
            root = root.Parent ?? throw new InvalidOperationException("Repository root not found.");
        }

        var output = Path.Combine(root.FullName, "src", project, "bin", target.Parent!.Name, target.Name);
        return File.Exists(Path.Combine(output, $"{project}.dll")) ? output : throw new FileNotFoundException($"{project} is not built.", output);
    }

    private static int FreePort()
    {
        using var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        return ((IPEndPoint)listener.LocalEndpoint).Port;
    }

    private static string RandomText() => Convert.ToHexString(RandomNumberGenerator.GetBytes(32));
}
