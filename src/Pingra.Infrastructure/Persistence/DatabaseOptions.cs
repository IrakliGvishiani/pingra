using System.ComponentModel.DataAnnotations;

namespace Pingra.Infrastructure.Persistence;

/// <summary>PostgreSQL settings, bound from the "Database" configuration section.</summary>
public sealed class DatabaseOptions
{
    public const string SectionName = "Database";

    /// <summary>Npgsql connection string. Supply real passwords through environment variables or user secrets.</summary>
    [Required]
    public string ConnectionString { get; set; } = string.Empty;

    /// <summary>Apply pending migrations when the API starts. Off unless enabled explicitly.</summary>
    public bool ApplyMigrationsOnStartup { get; set; }
}
