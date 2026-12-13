using System.Text;
using Microsoft.EntityFrameworkCore.Design;
using Microsoft.EntityFrameworkCore.Migrations.Design;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace Pingra.Api.DesignTime;

/// <summary>
/// Only for "dotnet ef" (this project is its startup project): new migrations are written as UTF-8 without a byte order mark and
/// with LF, as the repository stores them (.gitattributes, .editorconfig). The EF scaffolder writes a byte order mark and the line
/// ends of the machine; this one lets it write and then rewrites the files it wrote, changing nothing else. MigrationFileTests
/// fails for a migration that arrives otherwise.
/// </summary>
public sealed class MigrationFilesAsCommitted(MigrationsScaffolderDependencies dependencies) : MigrationsScaffolder(dependencies)
{
    private static readonly UTF8Encoding _withoutByteOrderMark = new(encoderShouldEmitUTF8Identifier: false);

    public override MigrationFiles Save(string projectDir, ScaffoldedMigration migration, string? outputDir, bool dryRun)
    {
        var files = base.Save(projectDir, migration, outputDir, dryRun);
        if (!dryRun)
        {
            foreach (var path in new[] { files.MigrationFile, files.MetadataFile, files.SnapshotFile })
            {
                if (path is not null && File.Exists(path))
                {
                    Normalize(path);
                }
            }
        }

        return files;
    }

    /// <summary>Drops a byte order mark and turns CRLF into LF.</summary>
    public static void Normalize(string path) =>
        File.WriteAllText(path, File.ReadAllText(path).Replace("\r\n", "\n", StringComparison.Ordinal), _withoutByteOrderMark);
}

/// <summary>Found by "dotnet ef" in the startup project.</summary>
public sealed class PingraDesignTimeServices : IDesignTimeServices
{
    public void ConfigureDesignTimeServices(IServiceCollection serviceCollection) =>
        serviceCollection.Replace(ServiceDescriptor.Scoped<IMigrationsScaffolder, MigrationFilesAsCommitted>());
}
