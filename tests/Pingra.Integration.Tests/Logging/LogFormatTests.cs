using System.Text.Json;
using Microsoft.Extensions.FileProviders;
using Microsoft.Extensions.Hosting;
using Pingra.Infrastructure.Logging;
using Serilog;
using Serilog.Context;

namespace Pingra.Integration.Tests.Logging;

/// <summary>
/// Outside Development both hosts write one JSON object per line (C2), with the correlation id as a property and without
/// secrets, also not in exception texts, which the scrubber of properties does not reach.
/// </summary>
public sealed class LogFormatTests
{
    private const string Template = "[{Level:u3}] [{CorrelationId}] {Message:lj}{NewLine}{Exception}";

    // Assembled from parts, so that the secret check does not see a whole key in the source.
    private static readonly string _key = "pgr_" + "0123456789abcdef" + "_" + new string('a', 64);
    private static readonly string _jwt = "eyJ" + "hbGciOiJIUzI1NiJ9" + ".eyJ" + "zdWIiOiIxMjM0NTY3ODkwIn0" + "." + "c2lnbmF0dXJlLXBhcnQtb25l";

    private sealed class FormattingSink(Serilog.Formatting.ITextFormatter formatter, TextWriter output) : Serilog.Core.ILogEventSink
    {
        public void Emit(Serilog.Events.LogEvent logEvent) => formatter.Format(logEvent, output);
    }

    private sealed class Environment(string name) : IHostEnvironment
    {
        public string EnvironmentName { get; set; } = name;

        public string ApplicationName { get; set; } = "test";

        public string ContentRootPath { get; set; } = ".";

        public IFileProvider ContentRootFileProvider { get; set; } = new NullFileProvider();
    }

    private static string Write(string environment, Action<Serilog.ILogger> log)
    {
        using var output = new StringWriter();
        using (var logger = new LoggerConfiguration()
            .Enrich.FromLogContext()
            .Enrich.With<SecretScrubber>()
            .WriteTo.Sink(new FormattingSink(LogFormat.For(new Environment(environment), Template), output))
            .CreateLogger())
        {
            log(logger);
        }

        return output.ToString();
    }

    [Theory]
    [InlineData("Production")]
    [InlineData("Staging")]
    public void Outside_development_each_event_is_one_json_line_with_the_correlation_id(string environment)
    {
        var text = Write(environment, logger =>
        {
            using (LogContext.PushProperty("CorrelationId", "c-123"))
            {
                logger.Information("Monitor {MonitorId} checked", 42);
            }

            logger.Warning("Second");
        });

        var lines = text.Split('\n', StringSplitOptions.RemoveEmptyEntries);
        Assert.Equal(2, lines.Length);
        var first = JsonDocument.Parse(lines[0]).RootElement;
        Assert.Equal("Information", first.GetProperty("Level").GetString());
        Assert.Equal("Monitor {MonitorId} checked", first.GetProperty("MessageTemplate").GetString());
        Assert.Equal("Monitor 42 checked", first.GetProperty("RenderedMessage").GetString());
        Assert.Equal("c-123", first.GetProperty("Properties").GetProperty("CorrelationId").GetString());
        Assert.Equal(42, first.GetProperty("Properties").GetProperty("MonitorId").GetInt32());
        Assert.True(first.TryGetProperty("Timestamp", out _));
        Assert.Equal("Warning", JsonDocument.Parse(lines[1]).RootElement.GetProperty("Level").GetString());
    }

    [Theory]
    [InlineData("Production")]
    [InlineData("Development")]
    public void Secrets_in_exception_texts_are_removed(string environment)
    {
        var text = Write(environment, logger =>
            logger.Error(new InvalidOperationException($"Rejected {_key} and Bearer {_jwt}"), "Failed with {Key}", _key));

        Assert.DoesNotContain(new string('a', 64), text, StringComparison.Ordinal);
        Assert.DoesNotContain(_jwt, text, StringComparison.Ordinal);
        Assert.Contains("pgr_0123456789abcdef_[redacted]", text, StringComparison.Ordinal);
        Assert.Contains("InvalidOperationException", text, StringComparison.Ordinal);
        if (environment == "Production")
        {
            Assert.Contains("Rejected pgr_0123456789abcdef_[redacted] and Bearer [redacted-jwt]", JsonDocument.Parse(text).RootElement.GetProperty("Exception").GetString(), StringComparison.Ordinal);
        }
    }

    [Fact]
    public void In_development_the_template_is_used()
    {
        var text = Write("Development", logger =>
        {
            using (LogContext.PushProperty("CorrelationId", "c-9"))
            {
                logger.Information("Hello {Name}", "Ada");
            }
        });

        Assert.Equal("[INF] [c-9] Hello Ada" + System.Environment.NewLine, text);
    }

    [Theory]
    [InlineData("Pingra.Api")]
    [InlineData("Pingra.Worker")]
    public void Both_hosts_write_to_the_console_through_the_format_and_not_from_their_settings(string host)
    {
        var root = new DirectoryInfo(AppContext.BaseDirectory);
        while (!File.Exists(Path.Combine(root.FullName, "Pingra.sln")))
        {
            root = root.Parent!;
        }

        var program = File.ReadAllText(Path.Combine(root.FullName, "src", host, "Program.cs"));
        Assert.Contains(".WriteTo.Console(LogFormat.For(builder.Environment,", program, StringComparison.Ordinal);
        foreach (var settings in Directory.GetFiles(Path.Combine(root.FullName, "src", host), "appsettings*.json"))
        {
            Assert.DoesNotContain("\"WriteTo\"", File.ReadAllText(settings), StringComparison.Ordinal);
        }
    }
}
