using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;

namespace Pingra.Infrastructure.Security;

/// <summary>
/// The repository contains local-only placeholder secrets. Outside Development a host must refuse
/// to start while any of them is still configured.
/// </summary>
public static class DevelopmentPlaceholderGuard
{
    private static readonly string[] _markers = ["change_me", "change-me", "changeme"];

    private static readonly string[] _guardedSections = ["ConnectionStrings", "Database", "Redis", "Jwt", "Email"];

    /// <summary>Call right after the host is built, before anything connects or listens.</summary>
    public static void EnsureNoDevelopmentPlaceholders(this IHost host)
    {
        var environment = host.Services.GetRequiredService<IHostEnvironment>();
        if (environment.IsDevelopment())
        {
            return;
        }

        var offending = FindPlaceholders(host.Services.GetRequiredService<IConfiguration>());
        if (offending.Count > 0)
        {
            // Key names only: values must never reach a log.
            throw new InvalidOperationException(
                $"Refusing to start in environment {environment.EnvironmentName}: development placeholder values are configured for "
                + $"{string.Join(", ", offending)}. Placeholders are for local development only.");
        }
    }

    public static IReadOnlyList<string> FindPlaceholders(IConfiguration configuration) =>
        [.. _guardedSections
            .SelectMany(section => configuration.GetSection(section).AsEnumerable())
            .Where(pair => pair.Value is not null && IsPlaceholder(pair.Value))
            .Select(pair => pair.Key)
            .Order(StringComparer.Ordinal)];

    public static bool IsPlaceholder(string value) =>
        _markers.Any(marker => value.Contains(marker, StringComparison.OrdinalIgnoreCase));
}
