using System.ComponentModel.DataAnnotations;

namespace Pingra.Infrastructure.Persistence;

/// <summary>PostgreSQL settings, bound from the "Database" configuration section.</summary>
public sealed class DatabaseOptions
{
    public const string SectionName = "Database";

    /// <summary>Npgsql connection string. Supply real passwords through environment variables or user secrets.</summary>
    [Required]
    public string ConnectionString { get; set; } = string.Empty;

    /// <summary>
    /// For migrations only: the owner of the tables (ADR 0020). The application itself connects with <see cref="ConnectionString"/>,
    /// a login in the role pingra_app, so that row level security applies to it. Empty: migrations use ConnectionString.
    /// </summary>
    public string? MigrationConnectionString { get; set; }

    /// <summary>Apply pending migrations when the API starts. Off unless enabled explicitly.</summary>
    public bool ApplyMigrationsOnStartup { get; set; }
}
