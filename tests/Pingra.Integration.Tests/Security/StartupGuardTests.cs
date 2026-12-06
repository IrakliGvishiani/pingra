using System.Diagnostics;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Options;
using Pingra.Infrastructure.Security;
using Pingra.Integration.Tests.Fixtures;

namespace Pingra.Integration.Tests.Security;

[Collection(ApiCollection.Name)]
public sealed class StartupGuardTests(ApiFixture fixture)
{
    private const string DevKey = "pingra_dev_change_me_jwt_signing_key_for_local_use_only";
    private const string DevDatabase = "Host=127.0.0.1;Port=1;Password=pingra_dev_change_me";

    [Theory]
    [InlineData("Production")]
    [InlineData("Staging")]
    public async Task Api_refuses_the_development_signing_key_outside_Development(string environment)
    {
        await using var factory = await fixture.CreateFactoryAsync(environment, jwtSigningKey: DevKey);
        var ex = Assert.Throws<InvalidOperationException>(() => factory.Server);
        Assert.Contains("Jwt:SigningKey", ex.Message, StringComparison.Ordinal);
        Assert.DoesNotContain(DevKey, ex.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Api_refuses_a_placeholder_connection_string_outside_Development()
    {
        await using var factory = await fixture.CreateFactoryAsync(
            "Production", databaseConnectionString: DevDatabase, settings: new() { ["Database:ConnectionString"] = DevDatabase });
        var ex = Assert.Throws<InvalidOperationException>(() => factory.Server);
        Assert.Contains("Database:ConnectionString", ex.Message, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("")]
    [InlineData("only-31-bytes-long-aaaaaaaaaaaa")]
    public async Task Api_refuses_a_short_signing_key(string key)
    {
        await using var factory = await fixture.CreateFactoryAsync("Production", jwtSigningKey: key);
        Assert.Throws<OptionsValidationException>(() => factory.Server);
    }

    [Fact]
    public async Task Api_starts_in_Production_with_real_values_and_in_Development_with_placeholders()
    {
        await using var production = await fixture.CreateFactoryAsync("Production");
        Assert.NotNull(production.Server);
        await using var development = await fixture.CreateFactoryAsync(jwtSigningKey: DevKey);
        Assert.NotNull(development.Server);
    }

    [Theory]
    [InlineData("pingra_dev_change_me", true)]
    [InlineData("CHANGEME", true)]
    [InlineData("Change-Me-now", true)]
    [InlineData("f3b1c9d27a", false)]
    public void Recognizes_placeholders(string value, bool expected) =>
        Assert.Equal(expected, DevelopmentPlaceholderGuard.IsPlaceholder(value));

    [Theory]
    [InlineData("Database:ConnectionString")]
    [InlineData("Redis:ConnectionString")]
    [InlineData("Jwt:SigningKey")]
    [InlineData("Email:Password")]
    [InlineData("Secrets:Encryption:Keys:any")]
    [InlineData("ConnectionStrings:Any")]
    public void Every_secret_section_is_guarded(string key)
    {
        var config = new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?> { [key] = "x_change_me_x" })
            .Build();
        Assert.Equal([key], DevelopmentPlaceholderGuard.FindPlaceholders(config));
    }

    /// <summary>The worker build output (the test folder mixes the files of all hosts).</summary>
    private static string WorkerDll()
    {
        var target = new DirectoryInfo(AppContext.BaseDirectory.TrimEnd(Path.DirectorySeparatorChar));
        var root = target;
        while (!File.Exists(Path.Combine(root.FullName, "Pingra.sln")))
        {
            root = root.Parent ?? throw new InvalidOperationException("Repository root not found.");
        }

        var path = Path.Combine(root.FullName, "src", "Pingra.Worker", "bin", target.Parent!.Name, target.Name, "Pingra.Worker.dll");
        return File.Exists(path) ? path : throw new FileNotFoundException("Worker is not built.", path);
    }

    [Theory]
    [InlineData("DEVKEY", "Refusing to start")]
    [InlineData(null, "")]
    [InlineData("c2hvcnQ=", "")]
    public async Task Api_refuses_a_placeholder_missing_or_short_encryption_key(string? key, string message)
    {
        var value = key == "DEVKEY" ? Convert.ToBase64String("pingra_dev_change_me_32_bytes_ok"u8) : key;
        await using var factory = await fixture.CreateFactoryAsync(
            "Production", settings: new() { ["Secrets:Encryption:Keys:test"] = value });
        var ex = Assert.ThrowsAny<Exception>(() => factory.Server);
        Assert.True(ex is InvalidOperationException or OptionsValidationException, ex.GetType().Name);
        Assert.Contains(message, ex.Message, StringComparison.Ordinal);
        Assert.Contains("Secrets:Encryption", ex.Message, StringComparison.Ordinal);
        if (!string.IsNullOrEmpty(value))
        {
            Assert.DoesNotContain(value, ex.ToString(), StringComparison.Ordinal);
        }
    }

    [Fact]
    public void The_development_key_is_recognized_although_it_is_base64()
    {
        Assert.True(DevelopmentPlaceholderGuard.IsPlaceholder(Convert.ToBase64String("pingra_dev_change_me_32_bytes_ok"u8)));
        Assert.False(DevelopmentPlaceholderGuard.IsPlaceholder(Convert.ToBase64String(new byte[32])));
    }

    [Theory]
    [InlineData("Database__ConnectionString")]
    [InlineData("Redis__ConnectionString")]
    public async Task Worker_process_refuses_placeholders_outside_Development(string variable)
    {
        // The real process: this covers Program.cs, not only the guard function.
        var start = new ProcessStartInfo("dotnet")
        {
            RedirectStandardError = true,
            RedirectStandardOutput = true,
            UseShellExecute = false,
        };
        start.ArgumentList.Add(WorkerDll());
        start.Environment["DOTNET_ENVIRONMENT"] = "Production";
        start.Environment[variable] = DevDatabase;

        using var process = Process.Start(start)!;
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
        timeout.CancelAfter(TimeSpan.FromSeconds(30));
        try
        {
            var output = process.StandardOutput.ReadToEndAsync(timeout.Token);
            var error = await process.StandardError.ReadToEndAsync(timeout.Token);
            await process.WaitForExitAsync(timeout.Token);
            Assert.NotEqual(0, process.ExitCode);
            Assert.Contains("Refusing to start", error + await output, StringComparison.Ordinal);
        }
        finally
        {
            if (!process.HasExited)
            {
                process.Kill();
            }
        }
    }
}
