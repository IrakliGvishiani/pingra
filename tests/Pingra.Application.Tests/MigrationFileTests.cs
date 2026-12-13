namespace Pingra.Application.Tests;

/// <summary>
/// Migrations are written by "dotnet ef", which used to write a byte order mark and CRLF line ends. The repository stores text as
/// UTF-8 without a byte order mark and with LF (.gitattributes, .editorconfig); the design-time scaffolder of the API keeps new
/// migrations that way (MigrationFilesAsCommitted). A migration that arrives otherwise fails here, before it is committed.
/// </summary>
public sealed class MigrationFileTests
{
    private static readonly byte[] _byteOrderMark = [0xEF, 0xBB, 0xBF];

    public static TheoryData<string> MigrationFiles()
    {
        var data = new TheoryData<string>();
        foreach (var file in Directory.EnumerateFiles(MigrationsDirectory(), "*.cs").Order(StringComparer.Ordinal))
        {
            data.Add(Path.GetFileName(file));
        }

        return data;
    }

    [Fact]
    public void The_migrations_are_found() => Assert.True(MigrationFiles().Count >= 39, $"Only {MigrationFiles().Count} migration files found.");

    [Theory]
    [MemberData(nameof(MigrationFiles))]
    public void A_migration_file_is_utf8_without_byte_order_mark_and_with_lf(string file)
    {
        var bytes = File.ReadAllBytes(Path.Combine(MigrationsDirectory(), file));

        Assert.False(bytes.AsSpan().StartsWith(_byteOrderMark), $"{file} starts with a byte order mark.");
        Assert.DoesNotContain((byte)'\r', bytes);
    }

    private static string MigrationsDirectory()
    {
        var directory = new DirectoryInfo(AppContext.BaseDirectory);
        while (!File.Exists(Path.Combine(directory.FullName, "Pingra.sln")))
        {
            directory = directory.Parent ?? throw new InvalidOperationException("Repository root not found.");
        }

        return Path.Combine(directory.FullName, "src", "Pingra.Infrastructure", "Persistence", "Migrations");
    }
}
