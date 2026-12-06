using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Nodes;
using Pingra.Integration.Tests.Fixtures;

namespace Pingra.Integration.Tests.Api;

/// <summary>
/// The OpenAPI document of the API that programs use with keys (docs/api.md). It is committed as docs/openapi/public-v1.json;
/// the test fails when the served document differs, so a change of the contract is always a visible change of that file.
/// After an intended change, run the test once with PINGRA_UPDATE_SNAPSHOTS=1 and review the diff.
/// </summary>
[Collection(AccountsCollection.Name)]
public sealed class PublicApiContractTests(AccountsFixture fixture)
{
    public const string Snapshot = "docs/openapi/public-v1.json";

    private static readonly JsonSerializerOptions Indented = new() { WriteIndented = true, Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping };

    private async Task<JsonNode> ServedAsync() =>
        JsonNode.Parse(await fixture.Http.GetStringAsync("/openapi/public-v1.json", TestContext.Current.CancellationToken))!;

    [Fact]
    public async Task The_key_api_contract_is_the_committed_snapshot()
    {
        var served = (await ServedAsync()).ToJsonString(Indented).ReplaceLineEndings("\n") + "\n";
        var path = Path.Combine(RepositoryRoot(), Snapshot);

        if (Environment.GetEnvironmentVariable("PINGRA_UPDATE_SNAPSHOTS") == "1")
        {
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            await File.WriteAllTextAsync(path, served, TestContext.Current.CancellationToken);
        }

        Assert.True(File.Exists(path), $"{Snapshot} is missing. Run the test with PINGRA_UPDATE_SNAPSHOTS=1 to create it.");
        var committed = (await File.ReadAllTextAsync(path, TestContext.Current.CancellationToken)).ReplaceLineEndings("\n");
        Assert.True(
            committed == served,
            $"The key API contract changed. If intended, run with PINGRA_UPDATE_SNAPSHOTS=1 and commit {Snapshot}.");
    }

    [Fact]
    public async Task The_document_has_exactly_the_key_endpoints_each_with_its_scope_and_the_key_schemes()
    {
        var document = await ServedAsync();
        var operations = document["paths"]!.AsObject()
            .SelectMany(p => p.Value!.AsObject().Select(o => (Path: p.Key, Method: o.Key.ToUpperInvariant(), Operation: o.Value!)))
            .ToList();

        Assert.Equal(14, operations.Count);
        Assert.All(operations, o => Assert.StartsWith("/api/v1/organizations/{orgId}/", o.Path, StringComparison.Ordinal));
        Assert.DoesNotContain(operations, o => o.Path.Contains("api-keys", StringComparison.Ordinal) || o.Path.Contains("channels", StringComparison.Ordinal));
        foreach (var (path, method, operation) in operations)
        {
            var required = operation["security"]!.AsArray().SelectMany(r => r!.AsObject().Select(s => s.Key)).ToList();
            Assert.True(required.Order().SequenceEqual(["ApiKey", "ApiKeyHeader"]), $"{method} {path}: {string.Join(", ", required)}");
            Assert.Matches("^(monitors|results|incidents):(read|write)$", operation["x-pingra-scope"]!.GetValue<string>());
            Assert.True(operation["responses"]!["429"] is not null, $"{method} {path} does not describe 429");
            Assert.True(operation["responses"]!["429"]!["headers"]!["Retry-After"] is not null, $"{method} {path} has no Retry-After");
        }

        var schemes = document["components"]!["securitySchemes"]!;
        Assert.Equal("bearer", schemes["ApiKey"]!["scheme"]!.GetValue<string>());
        Assert.Equal("X-Api-Key", schemes["ApiKeyHeader"]!["name"]!.GetValue<string>());
        Assert.Null(schemes["Bearer"]);
    }

    [Fact]
    public async Task The_full_document_offers_keys_only_where_they_are_accepted()
    {
        var json = await fixture.Http.GetStringAsync("/openapi/v1.json", TestContext.Current.CancellationToken);
        var paths = JsonNode.Parse(json)!["paths"]!;

        static List<string> Schemes(JsonNode operation) =>
            [.. operation["security"]!.AsArray().SelectMany(r => r!.AsObject().Select(s => s.Key)).Order()];

        Assert.Equal(["ApiKey", "ApiKeyHeader", "Bearer"], Schemes(paths["/api/v1/organizations/{orgId}/monitors"]!["get"]!));
        Assert.Equal(["Bearer"], Schemes(paths["/api/v1/organizations/{orgId}/api-keys"]!["get"]!));
    }

    private static string RepositoryRoot()
    {
        for (var directory = new DirectoryInfo(AppContext.BaseDirectory); directory is not null; directory = directory.Parent)
        {
            if (File.Exists(Path.Combine(directory.FullName, "Pingra.sln")))
            {
                return directory.FullName;
            }
        }

        throw new InvalidOperationException("Pingra.sln not found above the test assembly.");
    }
}
