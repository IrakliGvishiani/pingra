using Pingra.Domain.Common;

namespace Pingra.Domain.Tests;

public sealed class EmailAddressTests
{
    private static EmailAddress? Parse(string? value, out List<FieldError> errors)
    {
        errors = [];
        return EmailAddress.Parse(value, "field", errors);
    }

    [Fact]
    public void Keeps_the_spelling_and_normalizes_for_comparison()
    {
        var address = Parse("  Bob.Smith@Example.com ", out var errors);
        Assert.Empty(errors);
        Assert.Equal("Bob.Smith@Example.com", address!.Value);
        Assert.Equal("Bob.Smith@Example.com", address.ToString());
        Assert.Equal("BOB.SMITH@EXAMPLE.COM", address.Normalized);
    }

    [Fact]
    public void Addresses_that_differ_only_in_case_are_equal()
    {
        var a = Parse("bob@example.com", out _);
        var b = Parse("BOB@example.COM", out _);
        Assert.Equal(a, b);
        Assert.Equal(a!.GetHashCode(), b!.GetHashCode());
        Assert.NotEqual(a, Parse("bob2@example.com", out _));
    }

    [Theory]
    [InlineData(null, ErrorCodes.Required)]
    [InlineData(" ", ErrorCodes.Required)]
    [InlineData("nope", ErrorCodes.InvalidFormat)]
    [InlineData("a\u0007@example.com", ErrorCodes.InvalidFormat)]
    public void Invalid_input_gives_one_error_on_the_named_field_and_no_address(string? value, string code)
    {
        Assert.Null(Parse(value, out var errors));
        Assert.Equal(("field", code), (errors.Single().Field, errors.Single().Code));
    }

    [Fact]
    public void The_maximum_length_is_inclusive()
    {
        const string Domain = "@example.com";
        Assert.NotNull(Parse(new string('a', EmailAddress.MaxLength - Domain.Length) + Domain, out _));
        Assert.Null(Parse(new string('a', EmailAddress.MaxLength - Domain.Length + 1) + Domain, out var errors));
        Assert.Equal(ErrorCodes.TooLong, errors.Single().Code);
    }

    [Fact]
    public void Require_throws_the_field_error()
    {
        Assert.Equal("a@example.com", EmailAddress.Require("a@example.com", "email").Value);
        var ex = Assert.Throws<DomainException>(() => EmailAddress.Require("nope", "email"));
        Assert.Equal("email", ex.Errors.Single().Field);
    }

    [Fact]
    public void Normalize_also_takes_text_that_is_no_address() => Assert.Equal("NOPE", EmailAddress.Normalize(" nope "));

    [Fact]
    public void Addresses_are_immutable() => Immutability.AssertImmutable(typeof(EmailAddress));

    [Fact]
    public void A_stored_address_is_readable_even_if_the_rules_became_stricter() =>
        Assert.Equal("legacy", EmailAddress.FromStorage("legacy").Value);
}
