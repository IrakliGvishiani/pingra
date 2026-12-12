using Pingra.Integration.Tests.Fixtures;

namespace Pingra.Integration.Tests.Security;

/// <summary>
/// The real Worker process outside Development refuses placeholder values, and for exactly that reason: every other setting is
/// valid (<see cref="HostProcess.ValidProductionSettings"/>), and the whole refusal sentence is compared. The guard names every
/// key that holds a placeholder, so the sentence also proves that nothing else in the settings is one.
/// </summary>
public sealed class WorkerStartupGuardTests
{
    private const string PlaceholderConnection = "Host=127.0.0.1;Port=1;Password=pingra_dev_change_me";

    public static TheoryData<string, string, string> Placeholders => new()
    {
        { "Database__ConnectionString", "Database:ConnectionString", PlaceholderConnection },
        { "Redis__ConnectionString", "Redis:ConnectionString", PlaceholderConnection },
        { "Secrets__Encryption__Keys__k1", "Secrets:Encryption:Keys:k1", Convert.ToBase64String("placeholder_change_me_32_bytes_!"u8) },
        { "Email__Password", "Email:Password", "smtp_change_me" },
    };

    [Theory]
    [MemberData(nameof(Placeholders))]
    public async Task Worker_process_refuses_placeholders_outside_Development(string variable, string key, string placeholder)
    {
        var settings = HostProcess.ValidProductionSettings();
        settings[variable] = placeholder;

        var run = await HostProcess.RunAsync("Pingra.Worker", settings, TimeSpan.FromSeconds(60));

        Assert.True(run.ExitCode is not null, $"The Worker kept running with a placeholder in {key}:\n{run.Output}");
        Assert.NotEqual(0, run.ExitCode);
        var refusal = $"Refusing to start in environment Production: development placeholder values are configured for {key}. "
            + "Placeholders are for local development only.";
        Assert.True(run.Output.Contains(refusal, StringComparison.Ordinal), $"Expected the refusal for {key}, got:\n{run.Output}");
        Assert.DoesNotContain(placeholder, run.Output, StringComparison.Ordinal);
    }
}
