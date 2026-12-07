using System.Text.Json;
using System.Text.RegularExpressions;

namespace Pingra.Integration.Tests.Observability;

/// <summary>
/// The "observability" profile of compose (C3) is not started by the tests. These checks keep its files in step with the code:
/// the dashboard asks only for metrics that exist and shows every metric of Pingra, and Prometheus scrapes the management
/// ports that the hosts open.
/// </summary>
public sealed partial class ObservabilityConfigTests
{
    private static readonly string _root = FindRoot();

    private static string FindRoot()
    {
        var root = new DirectoryInfo(AppContext.BaseDirectory);
        while (!File.Exists(Path.Combine(root.FullName, "Pingra.sln")))
        {
            root = root.Parent ?? throw new InvalidOperationException("Repository root not found.");
        }

        return root.FullName;
    }

    private static string Read(params string[] path) => File.ReadAllText(Path.Combine([_root, .. path]));

    /// <summary>The block of one service in docker-compose.yml: from "  name:" to the next line indented by two spaces.</summary>
    private static string Service(string compose, string name)
    {
        var lines = compose.ReplaceLineEndings("\n").Split('\n');
        var start = Array.FindIndex(lines, l => l == $"  {name}:");
        Assert.True(start >= 0, $"Service {name} not found in docker-compose.yml.");
        var end = Array.FindIndex(lines, start + 1, l => l.Length > 2 && l[0] == ' ' && l[1] == ' ' && l[2] != ' ' && l[2] != '#');
        return string.Join('\n', lines[start..(end < 0 ? lines.Length : end)]);
    }

    /// <summary>Instrument names in the source ("pingra.checks.completed"), in the form Prometheus shows them (dots to underscores).</summary>
    private static HashSet<string> Instruments() =>
    [
        .. Directory.EnumerateFiles(Path.Combine(_root, "src"), "*.cs", SearchOption.AllDirectories)
            .Where(f => !f.Contains($"{Path.DirectorySeparatorChar}obj{Path.DirectorySeparatorChar}", StringComparison.Ordinal))
            .SelectMany(f => InstrumentPattern().Matches(File.ReadAllText(f)).Select(m => m.Groups[1].Value.Replace('.', '_'))),
    ];

    /// <summary>The metric names in the queries of the dashboard, without the suffixes that Prometheus adds.</summary>
    private static HashSet<string> DashboardMetrics()
    {
        using var dashboard = JsonDocument.Parse(Read("deploy", "observability", "grafana", "dashboards", "pingra.json"));
        var expressions = dashboard.RootElement.GetProperty("panels").EnumerateArray()
            .SelectMany(p => p.GetProperty("targets").EnumerateArray())
            .Select(t => t.GetProperty("expr").GetString()!)
            .ToList();
        Assert.NotEmpty(expressions);
        return [.. expressions.SelectMany(e => MetricPattern().Matches(e).Select(m => Strip(m.Value)))];
    }

    private static string Strip(string metric)
    {
        foreach (var suffix in new[] { "_bucket", "_sum", "_count", "_total", "_seconds" })
        {
            metric = metric.EndsWith(suffix, StringComparison.Ordinal) ? metric[..^suffix.Length] : metric;
        }

        return metric;
    }

    [Fact]
    public void The_dashboard_asks_only_for_metrics_that_exist()
    {
        var instruments = Instruments();
        Assert.True(instruments.Count >= 12, "The source scan found suspiciously few instruments.");
        Assert.Empty(DashboardMetrics().Except(instruments));
    }

    [Fact]
    public void Every_metric_of_pingra_is_on_the_dashboard() =>
        Assert.Empty(Instruments().Except(DashboardMetrics()));

    [Fact]
    public void Prometheus_scrapes_the_management_ports_that_the_hosts_open()
    {
        var prometheus = Read("deploy", "observability", "prometheus.yml");
        Assert.Contains("\"api:8081\"", prometheus, StringComparison.Ordinal);
        Assert.Contains("\"worker:8081\"", prometheus, StringComparison.Ordinal);

        var compose = Read("docker-compose.yml");
        var api = Service(compose, "api");
        Assert.Contains("ASPNETCORE_HTTP_PORTS: \"8080;8081\"", api, StringComparison.Ordinal);
        Assert.Contains("Management__Port: \"8081\"", api, StringComparison.Ordinal);

        // Compose runs the Worker in Development by default, whose appsettings choose another port (5081, next to dotnet run of the
        // API): the service has to set the port itself, or Prometheus and the EXPOSE of the image point at a closed port.
        Assert.Contains("Management__Port: \"8081\"", Service(compose, "worker"), StringComparison.Ordinal);
        Assert.Contains("EXPOSE 8081", Read("docker", "worker.Dockerfile"), StringComparison.Ordinal);
        Assert.Contains("\"Port\": 8081", Read("src", "Pingra.Worker", "appsettings.json"), StringComparison.Ordinal);

        // The management ports are for Prometheus inside the network of compose, never published.
        Assert.DoesNotContain(":8081\"", string.Join('\n', compose.Split('\n').Where(l => l.TrimStart().StartsWith("- \"127.0.0.1:", StringComparison.Ordinal))), StringComparison.Ordinal);
    }

    [Fact]
    public void Grafana_reads_the_dashboard_from_prometheus_without_a_default_password()
    {
        var datasource = Read("deploy", "observability", "grafana", "provisioning", "datasources", "prometheus.yml");
        Assert.Contains("uid: prometheus", datasource, StringComparison.Ordinal);
        Assert.Contains("url: http://prometheus:9090", datasource, StringComparison.Ordinal);

        using var dashboard = JsonDocument.Parse(Read("deploy", "observability", "grafana", "dashboards", "pingra.json"));
        Assert.All(
            dashboard.RootElement.GetProperty("panels").EnumerateArray(),
            p => Assert.Equal("prometheus", p.GetProperty("datasource").GetProperty("uid").GetString()));

        Assert.Contains("GF_SECURITY_ADMIN_PASSWORD: ${GRAFANA_ADMIN_PASSWORD:-grafana_dev_change_me}", Read("docker-compose.yml"), StringComparison.Ordinal);
    }

    [GeneratedRegex(@"Create(?:Counter|Histogram|ObservableGauge|UpDownCounter|Gauge)(?:<\w+>)?\(\s*""(pingra\.[a-z_.]+)""")]
    private static partial Regex InstrumentPattern();

    [GeneratedRegex(@"\bpingra_[a-z_]+")]
    private static partial Regex MetricPattern();
}
