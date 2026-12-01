using System.ComponentModel.DataAnnotations;
using System.Net;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Options;

namespace Pingra.Infrastructure.Checks;

/// <summary>Bound from "Checks".</summary>
public sealed class CheckOptions
{
    public const string SectionName = "Checks";

    /// <summary>The only host that may be opened outside Development.</summary>
    public const string DemoTarget = "demo-target";

    /// <summary>Exact host names that may resolve to loopback, private or unique-local addresses. For the demo target only.</summary>
    public string[] AllowedPrivateHosts { get; set; } = [];

    /// <summary>Mail, remote access, databases and caches. Port 80, 443 and everything that is not listed stays allowed.</summary>
    public static IReadOnlyList<int> DefaultBlockedPorts { get; } =
        [21, 22, 23, 25, 110, 143, 445, 465, 587, 993, 995, 1433, 1521, 2049, 3306, 3389, 5432, 5900, 6379, 9200, 11211, 27017];

    /// <summary>Replaces the default list. Not set by default, because the binder would add to a list that is.</summary>
    public int[]? BlockedPorts { get; set; }

    /// <summary>For each address of a name. All of them together have the connect timeout of the executor.</summary>
    [Range(typeof(TimeSpan), "00:00:00.100", "00:00:10")]
    public TimeSpan AddressConnectTimeout { get; set; } = TimeSpan.FromSeconds(5);
}

/// <summary>An open door to the internal network must not reach production by accident.</summary>
public static class OutboundHostsGuard
{
    /// <summary>Call right after the host is built, next to EnsureNoDevelopmentPlaceholders.</summary>
    public static void EnsureSafeOutboundHosts(this IHost host)
    {
        var hosts = host.Services.GetRequiredService<IOptions<CheckOptions>>().Value.AllowedPrivateHosts;
        var environment = host.Services.GetRequiredService<IHostEnvironment>();
        var refused = hosts.Where(h => !IsExactName(h) || (!environment.IsDevelopment() && h != CheckOptions.DemoTarget)).ToList();
        if (refused.Count > 0)
        {
            throw new InvalidOperationException(
                $"Refusing to start in environment {environment.EnvironmentName}: {CheckOptions.SectionName}:"
                + $"{nameof(CheckOptions.AllowedPrivateHosts)} must not contain {string.Join(", ", refused.Select(h => $"\"{h}\""))}. "
                + $"Only exact host names are possible, and outside Development only \"{CheckOptions.DemoTarget}\".");
        }
    }

    public static IServiceCollection AddPingraCheckOptions(this IServiceCollection services, IConfiguration configuration)
    {
        services.AddOptions<CheckOptions>().Bind(configuration.GetSection(CheckOptions.SectionName)).ValidateDataAnnotations().ValidateOnStart();
        services.AddSingleton(sp =>
        {
            var options = sp.GetRequiredService<IOptions<CheckOptions>>().Value;
            return new Application.Checks.OutboundTargetPolicy(
                options.AllowedPrivateHosts, options.BlockedPorts ?? CheckOptions.DefaultBlockedPorts);
        });
        return services;
    }

    /// <summary>No wildcard, no port, no address in any spelling.</summary>
    public static bool IsExactName(string host) =>
        host.Length > 0
        && host.All(c => char.IsAsciiLetterOrDigit(c) || c is '-' or '.')
        && char.IsAsciiLetterOrDigit(host[0]) && char.IsAsciiLetterOrDigit(host[^1])
        && !IPAddress.TryParse(host, out _)
        && Uri.CheckHostName(host) is UriHostNameType.Dns
        && !Application.Checks.OutboundTargetPolicy.IsRefusedName(host);
}
