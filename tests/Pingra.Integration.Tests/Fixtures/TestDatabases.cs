using System.Reflection;
using Pingra.Integration.Tests.Fixtures;
using Xunit.v3;

[assembly: ReleaseTestDatabases]

namespace Pingra.Integration.Tests.Fixtures;

/// <summary>
/// Which test owns which database (<see cref="PostgresFixture.NewTestDatabaseAsync"/>). Static, because every collection has a
/// fixture of its own and the hook at the end of a test does not know them.
/// </summary>
public static class TestDatabases
{
    private static readonly Lock _gate = new();
    private static readonly Dictionary<string, List<(PostgresFixture Fixture, string Name)>> _byTest = new(StringComparer.Ordinal);

    internal static void Register(string test, PostgresFixture fixture, string name)
    {
        lock (_gate)
        {
            if (!_byTest.TryGetValue(test, out var databases))
            {
                _byTest[test] = databases = [];
            }

            databases.Add((fixture, name));
        }
    }

    /// <summary>The test has finished: its databases go back to their fixtures, which drop them before making the next one.</summary>
    public static void Release(string test)
    {
        List<(PostgresFixture Fixture, string Name)>? databases;
        lock (_gate)
        {
            _byTest.Remove(test, out databases);
        }

        foreach (var (fixture, name) in databases ?? [])
        {
            fixture.Released(name);
        }
    }
}

/// <summary>Runs after every test of the assembly, also a failed one, and releases the databases it created.</summary>
[AttributeUsage(AttributeTargets.Assembly)]
public sealed class ReleaseTestDatabasesAttribute : BeforeAfterTestAttribute
{
    public override void After(MethodInfo methodUnderTest, IXunitTest test) => TestDatabases.Release(test.UniqueID);
}
