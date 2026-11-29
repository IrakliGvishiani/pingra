using System.Text.Json;
using Pingra.Domain.Common;
using Pingra.Domain.Monitors;

namespace Pingra.Domain.Tests.Monitors;

/// <summary>Driven by tests/shared/expected-status.json, which the web client uses for its parser, too.</summary>
public sealed class ExpectedStatusTests
{
    private static readonly JsonElement _vectors =
        JsonDocument.Parse(File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "shared", "expected-status.json"))).RootElement;

    private static ExpectedStatus? Parse(string? value, out List<FieldError> errors)
    {
        errors = [];
        return ExpectedStatus.Parse(value, "field", errors);
    }

    private static JsonElement.ArrayEnumerator Items(string name) => _vectors.GetProperty(name).EnumerateArray();

    public static TheoryData<string, string> Valid() =>
        [.. Items("valid").Select(v => (v.GetProperty("input").GetString()!, v.GetProperty("canonical").GetString()!))];

    public static TheoryData<string, string> Invalid() =>
        [.. Items("invalid").Select(v => (v.GetProperty("input").GetString()!, v.GetProperty("code").GetString()!))];

    [Fact]
    public void The_vector_file_is_not_empty()
    {
        Assert.True(Items("valid").Count() >= 15);
        Assert.True(Items("invalid").Count() >= 30);
        Assert.True(Items("matches").Count() >= 4);
    }

    [Theory]
    [MemberData(nameof(Valid))]
    public void Valid_input_has_a_canonical_form(string input, string canonical)
    {
        var status = Parse(input, out var errors);
        Assert.Empty(errors);
        Assert.Equal(canonical, status!.Value);
        Assert.True(canonical.Length <= ExpectedStatus.MaxCanonicalLength);
    }

    [Theory]
    [MemberData(nameof(Valid))]
    public void The_canonical_form_is_stable_and_equal(string input, string canonical)
    {
        Assert.Equal(canonical, Parse(canonical, out _)!.Value);
        Assert.Equal(Parse(input, out _), ExpectedStatus.FromStorage(canonical));
        Assert.Equal(Parse(input, out _)!.GetHashCode(), ExpectedStatus.FromStorage(canonical).GetHashCode());
    }

    [Theory]
    [MemberData(nameof(Invalid))]
    public void Invalid_input_has_one_error_with_a_code(string input, string code)
    {
        Assert.Null(Parse(input, out var errors));
        Assert.Equal(("field", code), (errors.Single().Field, errors.Single().Code));
    }

    [Fact]
    public void Null_is_required()
    {
        Assert.Null(Parse(null, out var errors));
        Assert.Equal(ErrorCodes.Required, errors.Single().Code);
    }

    [Fact]
    public void Matches_codes_and_ranges()
    {
        foreach (var vector in Items("matches"))
        {
            var status = Parse(vector.GetProperty("expression").GetString(), out _)!;
            Assert.All(vector.GetProperty("match").EnumerateArray(), c => Assert.True(status.Matches(c.GetInt32()), $"{status} {c}"));
            Assert.All(vector.GetProperty("noMatch").EnumerateArray(), c => Assert.False(status.Matches(c.GetInt32()), $"{status} {c}"));
        }
    }

    [Fact]
    public void The_default_is_any_success() => Assert.Equal(_vectors.GetProperty("default").GetString(), ExpectedStatus.Default.Value);

    [Fact]
    public void The_longest_canonical_form_fits()
    {
        var longest = string.Join(',', Enumerable.Range(0, 10).Select(i => $"{100 + i}-{500 + i}"));
        Assert.Equal(ExpectedStatus.MaxCanonicalLength, Parse(longest, out _)!.Value.Length);
    }

    [Fact]
    public void Is_immutable() => Immutability.AssertImmutable(typeof(ExpectedStatus));
}
