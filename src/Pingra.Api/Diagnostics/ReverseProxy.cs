using System.Net;
using Microsoft.AspNetCore.HttpOverrides;
using Microsoft.Extensions.Options;

namespace Pingra.Api.Diagnostics;

/// <summary>
/// Behind a reverse proxy the connection comes from the proxy, so every visitor would share its rate limit buckets. When switched
/// on, X-Forwarded-For is believed only from the listed proxies and networks, and only for <see cref="Hops"/> entries from the
/// right: what a client writes into the header itself is never used (ADR 0019).
/// </summary>
public sealed class ReverseProxyOptions
{
    public const string Section = "ReverseProxy";

    public bool Enabled { get; set; }

    /// <summary>Addresses of proxies whose X-Forwarded-For is believed, for example "10.0.0.1".</summary>
    public List<string?> TrustedProxies { get; set; } = [];

    /// <summary>Networks of such proxies in CIDR notation, for example "10.0.0.0/8". Never every address.</summary>
    public List<string?> TrustedNetworks { get; set; } = [];

    /// <summary>How many proxies stand in front of the API, each of them trusted. Usually 1.</summary>
    public int Hops { get; set; } = 1;

    internal IEnumerable<string> Proxies => TrustedProxies.Where(p => !string.IsNullOrWhiteSpace(p)).Select(p => p!.Trim());

    internal IEnumerable<string> Networks => TrustedNetworks.Where(n => !string.IsNullOrWhiteSpace(n)).Select(n => n!.Trim());
}

internal sealed class ReverseProxyOptionsValidator : IValidateOptions<ReverseProxyOptions>
{
    public ValidateOptionsResult Validate(string? name, ReverseProxyOptions options)
    {
        if (!options.Enabled)
        {
            return ValidateOptionsResult.Success;
        }

        var errors = new List<string>();
        if (!options.Proxies.Any() && !options.Networks.Any())
        {
            errors.Add("ReverseProxy:Enabled needs at least one entry in ReverseProxy:TrustedProxies or ReverseProxy:TrustedNetworks.");
        }

        errors.AddRange(options.Proxies.Where(p => !IPAddress.TryParse(p, out _))
            .Select(p => $"ReverseProxy:TrustedProxies: '{p}' is not an IP address."));
        foreach (var network in options.Networks)
        {
            if (!System.Net.IPNetwork.TryParse(network, out var parsed))
            {
                errors.Add($"ReverseProxy:TrustedNetworks: '{network}' is not a network in CIDR notation.");
            }
            else if (parsed.PrefixLength == 0)
            {
                errors.Add($"ReverseProxy:TrustedNetworks: '{network}' would trust every address.");
            }
        }

        if (options.Hops is < 1 or > 5)
        {
            errors.Add("ReverseProxy:Hops must be between 1 and 5.");
        }

        return errors.Count == 0 ? ValidateOptionsResult.Success : ValidateOptionsResult.Fail(errors);
    }
}

public static class ReverseProxySetup
{
    public static IServiceCollection AddPingraReverseProxy(this IServiceCollection services, IConfiguration configuration)
    {
        services.AddOptions<ReverseProxyOptions>().Bind(configuration.GetSection(ReverseProxyOptions.Section)).ValidateOnStart();
        services.AddSingleton<IValidateOptions<ReverseProxyOptions>, ReverseProxyOptionsValidator>();
        services.AddOptions<ForwardedHeadersOptions>().Configure<IOptions<ReverseProxyOptions>>((forwarded, proxy) =>
        {
            var settings = proxy.Value;
            forwarded.ForwardedHeaders = ForwardedHeaders.XForwardedFor; // only the address; the scheme and host are not used
            forwarded.ForwardLimit = settings.Hops;
            forwarded.KnownProxies.Clear(); // the defaults trust loopback
            forwarded.KnownIPNetworks.Clear();
            foreach (var address in settings.Proxies)
            {
                forwarded.KnownProxies.Add(IPAddress.Parse(address));
            }

            foreach (var network in settings.Networks)
            {
                forwarded.KnownIPNetworks.Add(System.Net.IPNetwork.Parse(network));
            }
        });
        return services;
    }

    /// <summary>First in the pipeline, so that logs, sessions and rate limits all see the same client address.</summary>
    public static WebApplication UsePingraReverseProxy(this WebApplication app)
    {
        if (app.Services.GetRequiredService<IOptions<ReverseProxyOptions>>().Value.Enabled)
        {
            app.UseForwardedHeaders();
        }

        return app;
    }
}
