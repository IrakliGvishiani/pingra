using System.Reflection;
using System.Runtime.CompilerServices;
using System.Xml.Linq;
using Pingra.Domain;

namespace Pingra.Application.Tests;

/// <summary>docs/engineering-standards.md as far as a machine can check it.</summary>
public sealed class GuardrailTests
{
    private const int MaxInterfaceMembers = 8;

    // "Interface name" -> reason. Empty: no interface is allowed to be bigger.
    private static readonly Dictionary<string, string> _bigInterfaces = [];

    // The only static randomness in Domain, and only for ids (ADR 0007). Secret tokens come from ITokenGenerator.
    private static readonly MethodInfo[] _allowedRandomness =
        [.. typeof(Guid).GetMethods().Where(m => m.Name == nameof(Guid.CreateVersion7))];

    private static readonly Type[] _applicationTypes =
        [.. ApplicationAssembly.Reference.GetTypes().Where(t => !t.IsDefined(typeof(CompilerGeneratedAttribute)) && !t.Name.Contains('<'))];

    private static MethodInfo[] OwnPublicMethods(Type type) =>
        type.GetMethods(BindingFlags.Public | BindingFlags.Instance | BindingFlags.Static | BindingFlags.DeclaredOnly);

    private static List<Type> UseCases() =>
        [.. _applicationTypes.Where(t => t.IsClass && OwnPublicMethods(t).Any(m => m.Name is "ExecuteAsync" or "Execute"))];

    [Fact]
    public void The_use_cases_are_found() =>
        // 10 for accounts and sessions, 2 for the profile, 16 for organizations. An empty list would pass every rule below.
        Assert.True(UseCases().Count >= 53, $"Only {UseCases().Count} use cases found.");

    [Fact]
    public void Use_case_classes_are_sealed() => Assert.Empty(UseCases().Where(t => !t.IsSealed).Select(t => t.Name));

    [Fact]
    public void A_use_case_class_does_exactly_one_thing() =>
        Assert.Empty(UseCases().Where(t => OwnPublicMethods(t).Length != 1).Select(t => t.Name));

    [Fact]
    public void Use_cases_do_not_inherit_from_each_other_or_from_a_base_class() =>
        Assert.Empty(UseCases().Where(t => t.BaseType != typeof(object)).Select(t => t.Name));

    [Fact]
    public void Use_cases_do_not_call_each_other()
    {
        var useCases = UseCases();
        Assert.Empty(useCases.Where(t => t.GetConstructors()
            .SelectMany(c => c.GetParameters())
            .Any(p => useCases.Contains(p.ParameterType))).Select(t => t.Name));
    }

    [Fact]
    public void No_class_is_a_service_locator() =>
        Assert.Empty(_applicationTypes.Where(t => t.GetConstructors()
            .SelectMany(c => c.GetParameters())
            .Any(p => p.ParameterType == typeof(IServiceProvider))).Select(t => t.Name));

    [Fact]
    public void Application_classes_are_sealed_static_or_abstract() =>
        Assert.Empty(_applicationTypes.Where(t => t.IsClass && !t.IsSealed && !t.IsAbstract).Select(t => t.Name));

    [Fact]
    public void Interfaces_are_small()
    {
        var interfaces = _applicationTypes.Where(t => t.IsInterface).ToList();
        Assert.NotEmpty(interfaces);
        Assert.Empty(interfaces
            .Where(t => MemberCount(t) > MaxInterfaceMembers && !_bigInterfaces.ContainsKey(t.Name))
            .Select(t => $"{t.Name}: {MemberCount(t)}"));

        static int MemberCount(Type type) =>
            type.GetInterfaces().Append(type).Sum(t =>
                t.GetMethods().Count(m => !m.IsSpecialName) + t.GetProperties().Length + t.GetEvents().Length);
    }

    [Fact]
    public void No_mediator_and_no_generic_repository()
    {
        Assert.DoesNotContain(
            ApplicationAssembly.Reference.GetReferencedAssemblies(), a => a.Name!.Contains("Mediat", StringComparison.OrdinalIgnoreCase));
        Assert.Empty(_applicationTypes.Where(t => t.IsInterface && t.IsGenericTypeDefinition).Select(t => t.Name));
    }

    [Theory]
    [InlineData("Pingra.Domain", "")]
    [InlineData("Pingra.Application", "Pingra.Domain")]
    [InlineData("Pingra.Infrastructure", "Pingra.Application")]
    [InlineData("Pingra.DemoTarget", "")]
    public void Projects_reference_only_the_layer_below(string project, string expected)
    {
        // Project files, not assemblies: the compiler drops references that are not used yet.
        var file = Path.Combine(RepositoryRoot(), "src", project, $"{project}.csproj");
        var references = XDocument.Load(file).Descendants("ProjectReference")
            .Select(r => Path.GetFileNameWithoutExtension(r.Attribute("Include")!.Value.Replace('\\', '/')));
        Assert.Equal(expected, string.Join(',', references));
    }

    [Fact]
    public void Domain_references_no_package() =>
        Assert.Empty(XDocument.Load(Path.Combine(RepositoryRoot(), "src", "Pingra.Domain", "Pingra.Domain.csproj"))
            .Descendants("PackageReference").Select(r => r.Attribute("Include")!.Value));

    [Fact]
    public void Domain_uses_no_static_randomness_except_version_7_ids() => Assert.Empty(
        CallsIn(DomainAssembly.Reference)
            .Where(call => IsRandom(call.Target) && !_allowedRandomness.Contains(call.Target))
            .Select(Describe));

    [Fact]
    public void Application_uses_no_static_randomness() =>
        Assert.Empty(CallsIn(ApplicationAssembly.Reference).Where(call => IsRandom(call.Target)).Select(Describe));

    [Fact]
    public void Domain_and_Application_do_not_read_the_clock() => Assert.Empty(
        CallsIn(DomainAssembly.Reference).Concat(CallsIn(ApplicationAssembly.Reference))
            .Where(call => IsClock(call.Target))
            .Select(Describe));

    [Fact]
    public void The_scan_sees_calls()
    {
        // Guards the scanner: if it found nothing, the rules above would pass without checking anything.
        Assert.Contains(CallsIn(DomainAssembly.Reference), c => _allowedRandomness.Contains(c.Target));

        var own = CallsIn(typeof(GuardrailTests).Assembly).ToList();
        Assert.Contains(own, c => IsRandom(c.Target) && c.Target.Name == nameof(Guid.NewGuid));
        Assert.Contains(own, c => c.Caller.Name == nameof(SampleDelegate) && IsRandom(c.Target));
        Assert.Contains(own, c => IsClock(c.Target) && c.Target.Name == "get_UtcNow");
    }

    private static bool IsRandom(MethodBase method) =>
        method.DeclaringType?.FullName is "System.Random" or "System.Security.Cryptography.RandomNumberGenerator"
        || (method.DeclaringType == typeof(Guid) && method.Name is nameof(Guid.NewGuid) or nameof(Guid.CreateVersion7));

    private static bool IsClock(MethodBase method) =>
        (method.DeclaringType == typeof(DateTime) || method.DeclaringType == typeof(DateTimeOffset))
            && method.Name is "get_Now" or "get_UtcNow" or "get_Today"
        || method.DeclaringType == typeof(System.Diagnostics.Stopwatch)
        || (method.DeclaringType == typeof(TimeProvider) && method.Name == "get_System");

    private static string Describe((MethodBase Caller, MethodBase Target) call) =>
        $"{call.Caller.DeclaringType}.{call.Caller.Name} calls {call.Target.DeclaringType?.Name}.{call.Target.Name}";

    /// <summary>
    /// Every method call in an assembly: any four bytes of a method body that resolve to a method are treated as a call.
    /// That can only find too much, never too little, and needs no IL library.
    /// </summary>
    private static IEnumerable<(MethodBase Caller, MethodBase Target)> CallsIn(Assembly assembly)
    {
        const BindingFlags All =
            BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance | BindingFlags.Static | BindingFlags.DeclaredOnly;
        foreach (var type in assembly.GetTypes())
        {
            foreach (var caller in type.GetMethods(All).Cast<MethodBase>().Concat(type.GetConstructors(All)))
            {
                var il = caller.GetMethodBody()?.GetILAsByteArray() ?? [];
                for (var i = 0; i + 5 <= il.Length; i++)
                {
                    // call 0x28, callvirt 0x6F, newobj 0x73, ldftn 0xFE06 (a method used as a delegate)
                    if (il[i] is 0x28 or 0x6F or 0x73 or 0x06 && Resolve(caller, BitConverter.ToInt32(il, i + 1)) is { } target)
                    {
                        yield return (caller, target);
                    }
                }
            }
        }
    }

    private static MethodBase? Resolve(MethodBase caller, int token)
    {
        try
        {
            return caller.Module.ResolveMethod(
                token,
                caller.DeclaringType?.GetGenericArguments(),
                caller.IsGenericMethod ? caller.GetGenericArguments() : null);
        }
        catch (ArgumentException)
        {
            return null; // not a method token
        }
    }

    private static string RepositoryRoot()
    {
        var directory = new DirectoryInfo(AppContext.BaseDirectory);
        while (!File.Exists(Path.Combine(directory.FullName, "Pingra.sln")))
        {
            directory = directory.Parent ?? throw new InvalidOperationException("Repository root not found.");
        }

        return directory.FullName;
    }

    // Sample calls for The_scan_sees_calls.
    private static Func<Guid> SampleDelegate() => Guid.NewGuid;

    private static (Guid Id, DateTimeOffset Now) Sample() => (Guid.NewGuid(), DateTimeOffset.UtcNow);
}
