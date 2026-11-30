using System.Net;
using System.Text.Json;
using Pingra.Domain.Checks;
using Pingra.Domain.Common;
using Pingra.Domain.Monitors;

namespace Pingra.Domain.Tests.Checks;

public sealed class AddressClassifierTests
{
    private static readonly JsonElement _vectors =
        JsonDocument.Parse(File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "shared", "ip-addresses.json"))).RootElement;

    public static TheoryData<string, string?> Addresses() => Read("addresses", "address", "reason");

    public static TheoryData<string, string?> Hosts() => Read("hosts", "host", "uri");

    public static TheoryData<string> Names() => [.. _vectors.GetProperty("names").EnumerateArray().Select(n => n.GetString()!)];

    private static TheoryData<string, string?> Read(string list, string first, string second)
    {
        var data = new TheoryData<string, string?>();
        foreach (var row in _vectors.GetProperty(list).EnumerateArray())
        {
            data.Add(row.GetProperty(first).GetString()!, row.GetProperty(second).GetString());
        }

        return data;
    }

    [Fact]
    public void There_are_vectors()
    {
        Assert.True(Addresses().Count > 100);
        Assert.True(Hosts().Count > 35);
        // Every reason is covered.
        Assert.Empty(Enum.GetNames<BlockReason>().Except(_vectors.GetProperty("addresses").EnumerateArray()
            .Select(a => a.GetProperty("reason").GetString())));
    }

    [Theory]
    [MemberData(nameof(Addresses))]
    public void Classifies(string address, string? reason) =>
        Assert.Equal(reason, AddressClassifier.FindBlockReason(IPAddress.Parse(address))?.ToString());

    [Theory]
    [MemberData(nameof(Hosts))]
    public void An_unusual_spelling_of_an_internal_address_does_not_slip_through(string host, string? uri)
    {
        var parsed = Uri.TryCreate($"http://{host}/", UriKind.Absolute, out var value);
        Assert.Equal(uri, parsed ? value!.IdnHost : null);

        // Refused by System.Uri, or an address that is blocked, or a name that is refused before DNS is asked.
        Assert.True(uri is null || IsBlockedLiteral(uri) || AddressClassifier.EndsInNumber(uri), $"{host} slips through as {uri}");

        // The same for the form that is stored.
        if (MonitorUrl.Parse($"http://{host}/", "url", []) is { } url)
        {
            var stored = new Uri(url.Value).IdnHost;
            Assert.True(IsBlockedLiteral(stored) || AddressClassifier.EndsInNumber(stored), $"{host} is stored as {url}");
        }
    }

    [Theory]
    [MemberData(nameof(Names))]
    public void Names_are_not_mistaken_for_numbers(string host) => Assert.False(AddressClassifier.EndsInNumber(host));

    [Theory]
    [InlineData("127.0.0.1", true)]
    [InlineData("::1", true)]
    [InlineData("10.0.0.1", true)]
    [InlineData("172.18.0.5", true)]
    [InlineData("fd00::1", true)]
    [InlineData("::ffff:127.0.0.1", true)]
    [InlineData("169.254.169.254", false)]
    [InlineData("fd00:ec2::254", false)]
    [InlineData("fd00:ec2:0:1::23", false)]
    [InlineData("fe80::1", false)]
    [InlineData("0.0.0.0", false)]
    [InlineData("100.64.0.1", false)]
    [InlineData("224.0.0.1", false)]
    [InlineData("8.8.8.8", false)]
    public void Local_is_only_loopback_private_and_unique_local(string address, bool local) =>
        Assert.Equal(local, AddressClassifier.IsLocal(IPAddress.Parse(address)));

    private static bool IsBlockedLiteral(string host) =>
        IPAddress.TryParse(host, out var address) && AddressClassifier.FindBlockReason(address) is not null;
}
