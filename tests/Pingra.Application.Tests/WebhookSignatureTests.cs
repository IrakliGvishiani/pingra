using System.Text;
using System.Text.Json;
using Pingra.Application.Alerts;

namespace Pingra.Application.Tests;

/// <summary>
/// tests/shared/webhook-signatures.json was made with openssl. It is also used by the Node example (scripts/check-webhook-docs.mjs).
/// </summary>
public sealed class WebhookSignatureTests
{
    private sealed record Vector(string Name, string Secret, long Timestamp, string Body, string Signature)
    {
        public byte[] Bytes => Encoding.UTF8.GetBytes(Body);

        public DateTimeOffset Time => DateTimeOffset.FromUnixTimeSeconds(Timestamp);
    }

    private static List<Vector> Vectors() => JsonSerializer.Deserialize<List<Vector>>(
        File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "shared", "webhook-signatures.json")), JsonSerializerOptions.Web)!;

    private static string Docs() => File.ReadAllText(Path.Combine(Root(), "docs", "webhooks.md")).ReplaceLineEndings("\n");

    private static string Root()
    {
        var directory = new DirectoryInfo(AppContext.BaseDirectory);
        while (!File.Exists(Path.Combine(directory.FullName, "Pingra.sln")))
        {
            directory = directory.Parent ?? throw new InvalidOperationException("Repository root not found.");
        }

        return directory.FullName;
    }

    [Fact]
    public void Signatures_match_the_vectors()
    {
        Assert.Equal(7, Vectors().Count);
        Assert.All(Vectors(), v => Assert.Equal(v.Signature, WebhookSignature.Create(v.Secret, v.Timestamp, v.Bytes)));
    }

    [Fact]
    public void The_example_accepts_the_vectors() =>
        Assert.All(Vectors(), v => Assert.True(PingraWebhook.IsValid(v.Secret, v.Signature, v.Bytes, v.Time), v.Name));

    [Fact]
    public void The_example_refuses_everything_else()
    {
        var v = Vectors()[0];
        Assert.False(PingraWebhook.IsValid(v.Secret + "x", v.Signature, v.Bytes, v.Time));
        Assert.False(PingraWebhook.IsValid(v.Secret, v.Signature, [.. v.Bytes, 32], v.Time));
        Assert.False(PingraWebhook.IsValid(v.Secret, v.Signature.Replace($"t={v.Timestamp}", $"t={v.Timestamp + 1}", StringComparison.Ordinal), v.Bytes, v.Time));
        Assert.All(
            new[] { "", "t=1", "v1=aa", "t=,v1=", "t=x,v1=aa", $"t={v.Timestamp},v1=", $"t={v.Timestamp},v1=Ä", v.Signature[..^1] },
            s => Assert.False(PingraWebhook.IsValid(v.Secret, s, v.Bytes, v.Time)));
    }

    [Theory]
    [InlineData(0, true)]
    [InlineData(300, true)]
    [InlineData(-300, true)]
    [InlineData(301, false)]
    [InlineData(-301, false)]
    public void The_example_refuses_messages_older_or_newer_than_five_minutes(int seconds, bool accepted)
    {
        var v = Vectors()[0];
        Assert.Equal(accepted, PingraWebhook.IsValid(v.Secret, v.Signature, v.Bytes, v.Time.AddSeconds(seconds)));
    }

    [Fact]
    public void The_documentation_shows_this_example()
    {
        var file = File.ReadAllText(Path.Combine(Root(), "tests", "Pingra.Application.Tests", "WebhookReceiver.cs")).ReplaceLineEndings("\n");
        var code = file.Split("// begin\n")[1].Split("// end")[0];
        Assert.Contains($"```csharp\n{code}```", Docs(), StringComparison.Ordinal);
    }

    [Fact]
    public void The_documentation_shows_the_first_vector()
    {
        var v = Vectors()[0];
        Assert.All(new[] { v.Secret, v.Body, v.Signature }, s => Assert.Contains(s, Docs(), StringComparison.Ordinal));
    }

    [Fact]
    public void The_payload_in_the_documentation_is_one_that_pingra_writes()
    {
        var payload = AlertPayload.Read(Vectors()[0].Body);
        Assert.Equal((1, "Opened", "Payments", "acme"), (payload.Version, payload.Event, payload.Monitor!.Name, payload.Organization.Slug));
        Assert.Equal(Vectors()[0].Body, JsonSerializer.Serialize(payload, JsonSerializerOptions.Web));
    }

    [Fact]
    public void Every_reason_that_is_stored_is_documented()
    {
        var reasons = typeof(Domain.Alerts.SendReasons).GetFields().Select(f => (string)f.GetValue(null)!).ToList();
        Assert.True(reasons.Count >= 11);
        Assert.All(reasons, r => Assert.Contains($"`{r}`", Docs(), StringComparison.Ordinal));

        // The web client has a text for each of them (delivery-text.spec.ts).
        var web = File.ReadAllText(Path.Combine(Root(), "web", "src", "testing", "reasons.ts"));
        Assert.All(reasons, r => Assert.Contains($"'{r}'", web, StringComparison.Ordinal));
    }
}
