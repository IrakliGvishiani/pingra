using System.ComponentModel.DataAnnotations;

namespace Pingra.Infrastructure.Redis;

/// <summary>Redis settings, bound from the "Redis" configuration section.</summary>
public sealed class RedisOptions
{
    public const string SectionName = "Redis";

    /// <summary>StackExchange.Redis configuration string, for example "localhost:6379".</summary>
    [Required]
    public string ConnectionString { get; set; } = string.Empty;

    /// <summary>Prefix of the cache keys, so several deployments can share one Redis.</summary>
    [Required]
    public string KeyPrefix { get; set; } = "pingra:";
}
