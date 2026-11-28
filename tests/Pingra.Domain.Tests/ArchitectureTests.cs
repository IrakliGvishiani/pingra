using Pingra.Domain;

namespace Pingra.Domain.Tests;

public sealed class ArchitectureTests
{
    [Fact]
    public void Domain_does_not_depend_on_any_other_Pingra_assembly()
    {
        var pingraReferences = DomainAssembly.Reference
            .GetReferencedAssemblies()
            .Where(a => a.Name!.StartsWith("Pingra.", StringComparison.Ordinal))
            .Select(a => a.Name)
            .ToList();

        Assert.Empty(pingraReferences);
    }

    [Fact]
    public void Domain_does_not_depend_on_frameworks_or_packages()
    {
        // Only the base class library is allowed (System.*, netstandard, mscorlib).
        var nonBcl = DomainAssembly.Reference
            .GetReferencedAssemblies()
            .Select(a => a.Name!)
            .Where(n => !n.StartsWith("System", StringComparison.Ordinal) && n is not "netstandard" and not "mscorlib")
            .ToList();

        Assert.Empty(nonBcl);
    }
}
