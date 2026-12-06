using Pingra.Domain.Common;
using Pingra.Domain.Monitors;
using Pingra.Domain.Organizations;

namespace Pingra.Domain.Tests.Monitors;

public sealed class MonitorUrlTests
{
    private static MonitorUrl? Parse(string? value, out List<FieldError> errors)
    {
        errors = [];
        return MonitorUrl.Parse(value, "url", errors);
    }

    [Theory]
    [InlineData("https://example.com", "https://example.com/")]
    [InlineData("  https://example.com/health  ", "https://example.com/health")]
    [InlineData("HTTPS://EXAMPLE.com/Path?Q=1", "https://example.com/Path?Q=1")]
    [InlineData("http://example.com:80/", "http://example.com/")]
    [InlineData("https://example.com:443/", "https://example.com/")]
    [InlineData("https://example.com:8443/x", "https://example.com:8443/x")]
    [InlineData("https://example.com/a#fragment", "https://example.com/a")]
    [InlineData("https://bücher.example/", "https://xn--bcher-kva.example/")]
    [InlineData("http://127.0.0.1:5090/ok", "http://127.0.0.1:5090/ok")]
    [InlineData("http://[::1]:8080/", "http://[::1]:8080/")]
    [InlineData("http://2130706433/", "http://127.0.0.1/")]
    [InlineData("https://example.com/a@b", "https://example.com/a@b")]
    [InlineData("https://example.com?mail=a@b", "https://example.com/?mail=a@b")]
    public void Valid_urls_are_normalized(string input, string expected)
    {
        var url = Parse(input, out var errors);
        Assert.Empty(errors);
        Assert.Equal(expected, url!.Value);
        Assert.Equal(expected, Parse(expected, out _)!.Value);
    }

    [Theory]
    [InlineData(null, ErrorCodes.Required)]
    [InlineData("  ", ErrorCodes.Required)]
    [InlineData("example.com", ErrorCodes.InvalidFormat)]
    [InlineData("/relative", ErrorCodes.InvalidFormat)]
    [InlineData("//example.com", ErrorCodes.InvalidFormat)]
    [InlineData("https://", ErrorCodes.InvalidFormat)]
    [InlineData("https:///path", ErrorCodes.InvalidFormat)]
    [InlineData("http:example.com", ErrorCodes.InvalidFormat)]
    [InlineData("https://exa mple.com", ErrorCodes.InvalidFormat)]
    [InlineData("https://example.com/a b", ErrorCodes.InvalidFormat)]
    [InlineData("https://example.com\\@evil.example", ErrorCodes.InvalidFormat)]
    [InlineData("https://example.com/\r\nHost: evil", ErrorCodes.InvalidFormat)]
    [InlineData("https://example.com:99999/", ErrorCodes.InvalidFormat)]
    [InlineData("https://example.com:0/", ErrorCodes.InvalidFormat)]
    [InlineData("javascript:alert(1)", ErrorCodes.InvalidFormat)]
    [InlineData("ftp://example.com", ErrorCodes.SchemeNotAllowed)]
    [InlineData("file:///etc/passwd", ErrorCodes.SchemeNotAllowed)]
    [InlineData("gopher://example.com", ErrorCodes.SchemeNotAllowed)]
    [InlineData("https://user@example.com", ErrorCodes.CredentialsNotAllowed)]
    [InlineData("https://user:pw@example.com", ErrorCodes.CredentialsNotAllowed)]
    [InlineData("https://@example.com", ErrorCodes.CredentialsNotAllowed)]
    [InlineData("https://:@example.com", ErrorCodes.CredentialsNotAllowed)]
    public void Invalid_urls_have_one_error_with_a_code(string? input, string code)
    {
        Assert.Null(Parse(input, out var errors));
        Assert.Equal(("url", code), (errors.Single().Field, errors.Single().Code));
    }

    [Fact]
    public void The_maximum_length_applies_to_input_and_normalized_form()
    {
        const string Start = "https://example.com/";
        Assert.NotNull(Parse(Start + new string('a', MonitorUrl.MaxLength - Start.Length), out _));

        Assert.Null(Parse(Start + new string('a', MonitorUrl.MaxLength - Start.Length + 1), out var tooLong));
        Assert.Equal(ErrorCodes.TooLong, tooLong.Single().Code);

        Assert.Null(Parse(Start + new string('ü', 1000), out var escaped));
        Assert.Equal(ErrorCodes.TooLong, escaped.Single().Code);
    }

    [Fact]
    public void Urls_are_equal_by_their_normalized_form()
    {
        Assert.Equal(Parse("HTTP://Example.com:80", out _), Parse("http://example.com/", out _));
        Assert.NotEqual(Parse("http://example.com/a", out _), Parse("http://example.com/A", out _));
    }

    [Fact]
    public void Is_immutable() => Immutability.AssertImmutable(typeof(MonitorUrl));
}

public sealed class CheckIntervalTests
{
    [Theory]
    [InlineData(30, null)]
    [InlineData(86_400, null)]
    [InlineData(29, ErrorCodes.OutOfRange)]
    [InlineData(86_401, ErrorCodes.OutOfRange)]
    [InlineData(0, ErrorCodes.OutOfRange)]
    [InlineData(-30, ErrorCodes.OutOfRange)]
    [InlineData(null, ErrorCodes.Required)]
    public void Bounds_are_inclusive(int? seconds, string? code)
    {
        var errors = new List<FieldError>();
        var interval = CheckInterval.Parse(seconds, "f", errors);
        Assert.Equal(code, errors.SingleOrDefault()?.Code);
        Assert.Equal(code is null ? seconds : null, interval?.Seconds);
    }

    [Fact]
    public void Intervals_are_equal_by_value_and_immutable()
    {
        Assert.Equal(CheckInterval.Parse(60, "f", []), CheckInterval.FromStorage(60));
        Assert.Equal(TimeSpan.FromMinutes(1), CheckInterval.FromStorage(60).Duration);
        Immutability.AssertImmutable(typeof(CheckInterval));
    }
}

public sealed class MonitorHeaderTests
{
    [Theory]
    [InlineData("Accept")]
    [InlineData("X-Custom_1.2")]
    [InlineData("!#$%&'*+-.^_`|~")]
    [InlineData("Secret")]
    [InlineData("Proxy")]
    [InlineData("Hostname")]
    [InlineData("Authorization")]
    public void Valid_names(string name) => Assert.Null(MonitorHeader.CheckName(name, "f"));

    [Theory]
    [InlineData(null, ErrorCodes.Required)]
    [InlineData("", ErrorCodes.Required)]
    [InlineData(" ", ErrorCodes.InvalidName)]
    [InlineData("a b", ErrorCodes.InvalidName)]
    [InlineData("a:b", ErrorCodes.InvalidName)]
    [InlineData("a\r\nb", ErrorCodes.InvalidName)]
    [InlineData("Accept\n", ErrorCodes.InvalidName)]
    [InlineData("ümlaut", ErrorCodes.InvalidName)]
    [InlineData("Host", ErrorCodes.ForbiddenHeader)]
    [InlineData("hOsT", ErrorCodes.ForbiddenHeader)]
    [InlineData("Content-Length", ErrorCodes.ForbiddenHeader)]
    [InlineData("Transfer-Encoding", ErrorCodes.ForbiddenHeader)]
    [InlineData("Connection", ErrorCodes.ForbiddenHeader)]
    [InlineData("Upgrade", ErrorCodes.ForbiddenHeader)]
    [InlineData("Keep-Alive", ErrorCodes.ForbiddenHeader)]
    [InlineData("TE", ErrorCodes.ForbiddenHeader)]
    [InlineData("Trailer", ErrorCodes.ForbiddenHeader)]
    [InlineData("Proxy-Authorization", ErrorCodes.ForbiddenHeader)]
    [InlineData("proxy-x", ErrorCodes.ForbiddenHeader)]
    [InlineData("Sec-Fetch-Site", ErrorCodes.ForbiddenHeader)]
    [InlineData("SEC-X", ErrorCodes.ForbiddenHeader)]
    public void Invalid_names(string? name, string code) => Assert.Equal(code, MonitorHeader.CheckName(name, "f")?.Code);

    [Theory]
    [InlineData("x", null)]
    [InlineData("Bearer abc, def; \t~", null)]
    [InlineData(null, ErrorCodes.Required)]
    [InlineData("", ErrorCodes.Required)]
    [InlineData("a\r\nX-Injected: 1", ErrorCodes.InvalidValue)]
    [InlineData("a\nb", ErrorCodes.InvalidValue)]
    [InlineData("a\rb", ErrorCodes.InvalidValue)]
    [InlineData("a\0b", ErrorCodes.InvalidValue)]
    [InlineData("zoë", ErrorCodes.InvalidValue)]
    public void Values(string? value, string? code) => Assert.Equal(code, MonitorHeader.CheckValue(value, "f")?.Code);

    [Fact]
    public void Length_limits_are_inclusive()
    {
        Assert.Null(MonitorHeader.CheckName(new string('a', MonitorHeader.MaxNameLength), "f"));
        Assert.Equal(ErrorCodes.TooLong, MonitorHeader.CheckName(new string('a', MonitorHeader.MaxNameLength + 1), "f")!.Code);
        Assert.Null(MonitorHeader.CheckValue(new string('a', MonitorHeader.MaxValueLength), "f"));
        Assert.Equal(ErrorCodes.TooLong, MonitorHeader.CheckValue(new string('a', MonitorHeader.MaxValueLength + 1), "f")!.Code);
    }

    [Fact]
    public void A_header_that_was_not_checked_cannot_be_created()
    {
        Assert.Throws<ArgumentException>(() => MonitorHeader.Plain("Host", "x"));
        Assert.Throws<ArgumentException>(() => MonitorHeader.Plain("X", "a\nb"));
        Assert.Throws<ArgumentException>(() => MonitorHeader.Secret("a b", new ProtectedValue("c")));
        Assert.Throws<ArgumentException>(() => MonitorHeader.Secret("X", new ProtectedValue("")));
    }

    [Fact]
    public void Secret_and_plain_headers_expose_only_their_own_value()
    {
        var plain = MonitorHeader.Plain("X", "v");
        var secret = MonitorHeader.Secret("X", new ProtectedValue("cipher"));
        Assert.Equal((false, "v", null), (plain.IsSecret, plain.PlainValue, plain.SecretValue));
        Assert.True(secret.IsSecret);
        Assert.Null(secret.PlainValue);
        Assert.Equal("cipher", secret.SecretValue!.Ciphertext);
    }

    [Fact]
    public void Nothing_prints_a_value()
    {
        Assert.Equal("X", MonitorHeader.Plain("X", "visible").ToString());
        Assert.Equal("X", MonitorHeader.Secret("X", new ProtectedValue("cipher")).ToString());
        Assert.DoesNotContain("cipher", new ProtectedValue("cipher").ToString(), StringComparison.Ordinal);
    }

    [Fact]
    public void Headers_are_equal_by_name_regardless_of_case_and_by_value()
    {
        Assert.Equal(MonitorHeader.Plain("accept", "a"), MonitorHeader.Plain("Accept", "a"));
        Assert.Equal(MonitorHeader.Plain("accept", "a").GetHashCode(), MonitorHeader.Plain("Accept", "a").GetHashCode());
        Assert.NotEqual(MonitorHeader.Plain("Accept", "a"), MonitorHeader.Plain("Accept", "A"));
        Assert.NotEqual(MonitorHeader.Plain("X", "c"), MonitorHeader.Secret("X", new ProtectedValue("c")));
        Immutability.AssertImmutable(typeof(MonitorHeader));
    }
}

public sealed class MonitorPlanPolicyTests
{
    private static readonly Plan _plan = Plan.Define(Guid.NewGuid(), "P", 3, 300, 7, 1, 1, 1, 60);

    [Theory]
    [InlineData(0)]
    [InlineData(2)]
    public void Below_the_limit_another_monitor_is_allowed(int usage) => _plan.EnsureRoomForMonitor(usage);

    [Theory]
    [InlineData(3)]
    [InlineData(4)]
    public void At_the_limit_the_refusal_names_limit_and_usage(int usage)
    {
        var ex = Assert.Throws<DomainException>(() => _plan.EnsureRoomForMonitor(usage));
        Assert.Equal((ErrorKind.Forbidden, ErrorCodes.PlanLimitReached), (ex.Kind, ex.Code));
        Assert.Equal((3, usage), (ex.Extensions["limit"], ex.Extensions["usage"]));
    }

    [Theory]
    [InlineData(299, ErrorCodes.IntervalBelowPlanMinimum)]
    [InlineData(300, null)]
    [InlineData(301, null)]
    public void The_interval_must_reach_the_plan_minimum(int seconds, string? code) =>
        Assert.Equal(code, _plan.CheckInterval(CheckInterval.FromStorage(seconds), "intervalSeconds")?.Code);
}
