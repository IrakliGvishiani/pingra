using System.Xml.Linq;

namespace Pingra.Integration.Tests.Architecture;

/// <summary>
/// Rules for Directory.Packages.props. Microsoft ships ASP.NET Core, EF Core and the runtime libraries as one release train: a
/// security fix comes as one servicing version (10.0.15 to 10.0.16) for all of them. NuGet audit fails the restore when one of
/// them stays behind (warnings are errors), so they move together, and so do the packages of the train that only reach Pingra
/// through other libraries: those libraries bring older versions (Microsoft.IdentityModel brings Microsoft.Bcl.Cryptography).
/// </summary>
public sealed class PackageVersionTests
{
    /// <summary>Id prefixes of the packages built from dotnet/runtime, dotnet/aspnetcore and dotnet/efcore.</summary>
    private static readonly string[] _trainPrefixes = ["Microsoft.AspNetCore.", "Microsoft.EntityFrameworkCore", "Microsoft.Extensions.", "Microsoft.Bcl."];

    /// <summary>Packages with a train prefix that ship from dotnet/extensions, with their own version line.</summary>
    private static readonly string[] _notInTrain = ["Microsoft.Extensions.TimeProvider.Testing", "Microsoft.Extensions.Diagnostics.Testing"];

    /// <summary>Packages of the train that arrive transitively with an older version, so they are pinned centrally.</summary>
    private static readonly string[] _pinnedTransitive = ["Microsoft.Bcl.Cryptography"];

    private static readonly XDocument _props = LoadProps();

    private static XDocument LoadProps()
    {
        var root = new DirectoryInfo(AppContext.BaseDirectory);
        while (!File.Exists(Path.Combine(root.FullName, "Pingra.sln")))
        {
            root = root.Parent ?? throw new InvalidOperationException("Repository root not found.");
        }

        return XDocument.Load(Path.Combine(root.FullName, "Directory.Packages.props"));
    }

    private static Dictionary<string, string> Versions() =>
        _props.Descendants("PackageVersion").ToDictionary(p => (string)p.Attribute("Include")!, p => (string)p.Attribute("Version")!);

    private static bool InTrain(string id) =>
        _trainPrefixes.Any(p => id.StartsWith(p, StringComparison.Ordinal)) && !_notInTrain.Contains(id, StringComparer.Ordinal);

    [Fact]
    public void The_packages_of_the_dotnet_release_train_share_one_servicing_version()
    {
        var train = Versions().Where(p => InTrain(p.Key)).ToList();
        Assert.True(train.Count >= 10, "Suspiciously few packages of the release train.");
        Assert.Single(train.Select(p => p.Value).Distinct());
    }

    [Fact]
    public void Transitive_packages_of_the_train_are_pinned_with_it()
    {
        Assert.Equal("true", (string?)_props.Descendants("CentralPackageTransitivePinningEnabled").SingleOrDefault());

        var versions = Versions();
        var train = versions["Microsoft.AspNetCore.Identity.EntityFrameworkCore"];
        Assert.All(_pinnedTransitive, id => Assert.Equal(train, versions.GetValueOrDefault(id)));
    }

    [Fact]
    public void Pre_release_packages_are_pinned_to_exactly_one_version()
    {
        var prerelease = Versions().Where(p => p.Value.Contains('-', StringComparison.Ordinal)).ToList();
        Assert.NotEmpty(prerelease);
        Assert.All(prerelease, p => Assert.Matches(@"^\[[^,\]]+\]$", p.Value));
    }
}
