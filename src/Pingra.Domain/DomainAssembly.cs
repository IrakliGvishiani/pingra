using System.Reflection;

namespace Pingra.Domain;

/// <summary>Anchor for the Domain assembly (architecture tests, assembly scanning).</summary>
public static class DomainAssembly
{
    public static Assembly Reference => typeof(DomainAssembly).Assembly;
}
