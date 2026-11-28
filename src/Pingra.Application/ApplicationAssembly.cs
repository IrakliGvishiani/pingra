using System.Reflection;

namespace Pingra.Application;

/// <summary>Anchor for the Application assembly (architecture tests, assembly scanning).</summary>
public static class ApplicationAssembly
{
    public static Assembly Reference => typeof(ApplicationAssembly).Assembly;
}
