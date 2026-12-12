using System.Reflection;
using Pingra.Domain.Common;
using Pingra.Domain.Organizations;

namespace Pingra.Domain.Tests;

public sealed class OrganizationSlugTests
{
    private static OrganizationSlug? Parse(string? value, out List<FieldError> errors)
    {
        errors = [];
        return OrganizationSlug.Parse(value, "field", errors);
    }

    [Theory]
    [InlineData("abc")]
    [InlineData("a-1-b")]
    [InlineData("  trimmed ")]
    public void Valid_input_gives_a_slug_and_no_errors(string value)
    {
        var slug = Parse(value, out var errors);
        Assert.Equal(value.Trim(), slug!.Value);
        Assert.Equal(value.Trim(), slug.ToString());
        Assert.Empty(errors);
    }

    [Theory]
    [InlineData(null, ErrorCodes.Required)]
    [InlineData("   ", ErrorCodes.Required)]
    [InlineData("ab", ErrorCodes.InvalidFormat)]
    [InlineData("UPPER", ErrorCodes.InvalidFormat)]
    [InlineData("www", ErrorCodes.Reserved)]
    public void Invalid_input_gives_one_error_on_the_named_field_and_no_slug(string? value, string code)
    {
        Assert.Null(Parse(value, out var errors));
        Assert.Equal(("field", code), (errors.Single().Field, errors.Single().Code));
    }

    [Fact]
    public void Length_limits_are_inclusive()
    {
        Assert.NotNull(Parse(new string('a', OrganizationSlug.MinLength), out _));
        Assert.NotNull(Parse(new string('a', OrganizationSlug.MaxLength), out _));
        Assert.Null(Parse(new string('a', OrganizationSlug.MinLength - 1), out _));
        Assert.Null(Parse(new string('a', OrganizationSlug.MaxLength + 1), out _));
    }

    [Fact]
    public void Slugs_are_equal_by_value()
    {
        Assert.Equal(Parse("acme", out _), OrganizationSlug.FromStorage("acme"));
        Assert.Equal(Parse("acme", out _)!.GetHashCode(), OrganizationSlug.FromStorage("acme").GetHashCode());
        Assert.NotEqual(Parse("acme", out _), Parse("acme-2", out _));
    }

    [Fact]
    public void Slugs_are_immutable() => Immutability.AssertImmutable(typeof(OrganizationSlug));

    [Fact]
    public void A_stored_slug_is_readable_even_if_the_rules_became_stricter() =>
        Assert.Equal("admin", OrganizationSlug.FromStorage("admin").Value);
}

public sealed class PlanTests
{
    private static Plan Define(
        string name = "X", int monitors = 1, int interval = 1, int retention = 1, int channels = 0, int keys = 0, int pages = 0, int apiRequests = 1) =>
        Plan.Define(Guid.NewGuid(), name, monitors, interval, retention, channels, keys, pages, apiRequests);

    [Fact]
    public void Smallest_allowed_limits()
    {
        var plan = Define();
        Assert.Equal((1, 1, 1), (plan.MaxMonitors, plan.MinIntervalSeconds, plan.RawRetentionDays));
        Assert.Equal((0, 0, 0), (plan.MaxChannels, plan.MaxApiKeys, plan.MaxStatusPages));
    }

    [Fact]
    public void Invalid_plans_cannot_be_created()
    {
        Assert.ThrowsAny<ArgumentException>(() => Define(name: " "));
        Assert.ThrowsAny<ArgumentException>(() => Define(name: new string('x', Plan.NameMaxLength + 1)));
        Assert.ThrowsAny<ArgumentException>(() => Define(monitors: 0));
        Assert.ThrowsAny<ArgumentException>(() => Define(interval: 0));
        Assert.ThrowsAny<ArgumentException>(() => Define(retention: 0));
        Assert.ThrowsAny<ArgumentException>(() => Define(channels: -1));
        Assert.ThrowsAny<ArgumentException>(() => Define(keys: -1));
        Assert.ThrowsAny<ArgumentException>(() => Define(pages: -1));
        Assert.ThrowsAny<ArgumentException>(() => Define(apiRequests: 0));
        Assert.ThrowsAny<ArgumentException>(() => Define(apiRequests: Plan.MaxApiRequestsPerMinute + 1));
        Assert.ThrowsAny<ArgumentException>(() => Plan.Define(Guid.Empty, "X", 1, 1, 1, 1, 1, 1, 1));
    }

    [Fact]
    public void Limits_have_no_public_setters() => Immutability.AssertImmutable(typeof(Plan));

    [Fact]
    public void The_seeded_plans_have_the_agreed_limits() => Assert.Equal(
        [("Free", 5, 300, 7, 1, 1, 1, 60, 10, 100, 20), ("Pro", 50, 30, 30, 10, 10, 5, 600, 60, 2000, 200)],
        Plan.Seed.Select(p => (
            p.Name, p.MaxMonitors, p.MinIntervalSeconds, p.RawRetentionDays, p.MaxChannels, p.MaxApiKeys, p.MaxStatusPages, p.ApiRequestsPerMinute,
            p.RequestRunsPerMinute, p.RequestRunsPerDay, p.RequestHistorySize)));

    [Fact]
    public void Request_runner_limits_must_be_positive_and_fit_the_rate_limiter()
    {
        Assert.ThrowsAny<ArgumentException>(() => Plan.Define(Guid.NewGuid(), "X", 1, 1, 1, 1, 1, 1, 1, requestRunsPerMinute: 0));
        Assert.ThrowsAny<ArgumentException>(() => Plan.Define(Guid.NewGuid(), "X", 1, 1, 1, 1, 1, 1, 1, requestRunsPerDay: 0));
        Assert.ThrowsAny<ArgumentException>(() => Plan.Define(Guid.NewGuid(), "X", 1, 1, 1, 1, 1, 1, 1, requestRunsPerDay: Plan.MaxApiRequestsPerMinute + 1));
        Assert.ThrowsAny<ArgumentException>(() => Plan.Define(Guid.NewGuid(), "X", 1, 1, 1, 1, 1, 1, 1, requestHistorySize: 0));
        Assert.ThrowsAny<ArgumentException>(() => Plan.Define(Guid.NewGuid(), "X", 1, 1, 1, 1, 1, 1, 1, requestHistorySize: Plan.MaxRequestHistorySize + 1));
    }
}

internal static class Immutability
{
    public static void AssertImmutable(Type type)
    {
        Assert.True(type.IsSealed);
        Assert.Empty(type.GetConstructors(BindingFlags.Public | BindingFlags.Instance));
        Assert.Empty(type.GetProperties().Where(p => p.SetMethod is { IsPublic: true }).Select(p => p.Name));
        Assert.Empty(type.GetFields(BindingFlags.Public | BindingFlags.Instance).Select(f => f.Name));
    }
}
