using System.Text.Json;
using Pingra.Domain.Requests;

namespace Pingra.Domain.Tests.Requests;

/// <summary>
/// The table in tests/contracts/secret-names.json is shared with the web client (secret-names.spec.ts): both implementations of
/// the name heuristic must give the same answer for every row, or the client would copy a value as plain text that the server
/// treats as a secret, or the other way round.
/// </summary>
public sealed class SecretNamesContractTests
{
    public static TheoryData<string, string, bool> Rows()
    {
        var rows = new TheoryData<string, string, bool>();
        using var table = JsonDocument.Parse(File.ReadAllText(TablePath()));
        foreach (var row in table.RootElement.GetProperty("names").EnumerateArray())
        {
            rows.Add(row.GetProperty("kind").GetString()!, row.GetProperty("name").GetString()!, row.GetProperty("secret").GetBoolean());
        }

        return rows;
    }

    [Fact]
    public void The_table_has_secret_and_plain_names() =>
        Assert.True(Rows().Count(r => r.Data.Item3) >= 20 && Rows().Count(r => !r.Data.Item3) >= 15, "The table is too small.");

    [Theory]
    [MemberData(nameof(Rows))]
    public void Agrees_with_the_shared_table(string kind, string name, bool secret) =>
        Assert.True(SecretNames.IsSecretLike(name) == secret, $"{kind} name \"{name}\" should {(secret ? string.Empty : "not ")}be secret.");

    private static string TablePath()
    {
        var directory = new DirectoryInfo(AppContext.BaseDirectory);
        while (!File.Exists(Path.Combine(directory.FullName, "Pingra.sln")))
        {
            directory = directory.Parent ?? throw new InvalidOperationException("Repository root not found.");
        }

        return Path.Combine(directory.FullName, "tests", "contracts", "secret-names.json");
    }
}
