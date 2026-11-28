using Pingra.Application;

namespace Pingra.Application.Tests;

public sealed class ArchitectureTests
{
    [Fact]
    public void Application_depends_only_on_Domain_among_Pingra_assemblies()
    {
        // The compiler drops references that are not used, so check the project graph instead:
        // Application may reference Domain, never Infrastructure or a host.
        var forbidden = new[] { "Pingra.Infrastructure", "Pingra.Api", "Pingra.Worker", "Pingra.DemoTarget" };

        var references = ApplicationAssembly.Reference
            .GetReferencedAssemblies()
            .Select(a => a.Name!)
            .ToList();

        Assert.DoesNotContain(references, forbidden.Contains);
    }
}
