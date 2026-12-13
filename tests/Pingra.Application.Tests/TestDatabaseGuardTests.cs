using System.Text.RegularExpressions;

namespace Pingra.Application.Tests;

/// <summary>
/// The integration tests create their databases only through PostgresFixture.NewTestDatabaseAsync, which registers each one and
/// drops it after its test, also a failed one. Databases that were never dropped filled the memory of the machine in full runs
/// (more than 200 per run, about 9 MB each in the page cache of Docker's VM). These rules scan the sources of the integration tests,
/// so a new way around the helper fails here, without Docker.
/// </summary>
public sealed partial class TestDatabaseGuardTests
{
    private const string Fixture = "Fixtures/PostgresFixture.cs";

    private static readonly Lazy<IReadOnlyList<(string Path, string Text)>> _sources = new(() =>
    [
        .. Directory.EnumerateFiles(IntegrationTestsDirectory(), "*.cs", SearchOption.AllDirectories)
            .Where(f => !f.Contains($"{Path.DirectorySeparatorChar}obj{Path.DirectorySeparatorChar}", StringComparison.Ordinal)
                && !f.Contains($"{Path.DirectorySeparatorChar}bin{Path.DirectorySeparatorChar}", StringComparison.Ordinal))
            .Select(f => (Path.GetRelativePath(IntegrationTestsDirectory(), f).Replace('\\', '/'), File.ReadAllText(f)))
            .Order(),
    ]);

    [Fact]
    public void The_sources_are_found() => Assert.True(_sources.Value.Count > 80, $"Only {_sources.Value.Count} sources found.");

    [Fact]
    public void Only_the_fixture_creates_databases() =>
        Assert.Equal([Fixture], Matching(CreateDatabase()));

    [Fact]
    public void Only_the_fixture_starts_a_postgres_container() =>
        Assert.Equal([Fixture], Matching(PostgresContainer()));

    [Fact]
    public void Tests_create_databases_through_the_registering_helper_only() =>
        Assert.Empty(Matching(UnregisteredCreation()));

    [Fact]
    public void The_helper_and_its_cleanup_after_every_test_exist()
    {
        var fixture = Assert.Single(_sources.Value, s => s.Path == Fixture).Text;
        Assert.Contains("public async Task<string> NewTestDatabaseAsync(", fixture, StringComparison.Ordinal);
        Assert.Contains(_sources.Value, s => s.Text.Contains("[assembly: ReleaseTestDatabases]", StringComparison.Ordinal));
    }

    private static List<string> Matching(Regex pattern) => [.. _sources.Value.Where(s => pattern.IsMatch(s.Text)).Select(s => s.Path)];

    [GeneratedRegex("CREATE\\s+DATABASE", RegexOptions.IgnoreCase)]
    private static partial Regex CreateDatabase();

    [GeneratedRegex("new\\s+PostgreSqlBuilder\\b")]
    private static partial Regex PostgresContainer();

    // The old fixture method that created a database without registering it.
    [GeneratedRegex("\\bCreateDatabaseAsync\\s*\\(")]
    private static partial Regex UnregisteredCreation();

    private static string IntegrationTestsDirectory()
    {
        var directory = new DirectoryInfo(AppContext.BaseDirectory);
        while (!File.Exists(Path.Combine(directory.FullName, "Pingra.sln")))
        {
            directory = directory.Parent ?? throw new InvalidOperationException("Repository root not found.");
        }

        return Path.Combine(directory.FullName, "tests", "Pingra.Integration.Tests");
    }
}
