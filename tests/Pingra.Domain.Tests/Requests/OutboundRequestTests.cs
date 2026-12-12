using Pingra.Domain.Common;
using Pingra.Domain.Monitors;
using Pingra.Domain.Requests;

namespace Pingra.Domain.Tests.Requests;

/// <summary>The request of the runner: what may be sent at all, before the SSRF guard decides where it may go.</summary>
public sealed class OutboundRequestTests
{
    private static readonly RequestLimits _limits = new(MaxUrlLength: 2048, MaxHeaders: 3, MaxHeaderBytes: 200, MaxBodyBytes: 16);

    private static MonitorUrl Url(string value = "https://example.com/a?b=1") => MonitorUrl.Parse(value, "url", [])!;

    private static (OutboundRequest? Request, List<FieldError> Errors) Create(
        RequestMethod method = RequestMethod.GET,
        string url = "https://example.com/a?b=1",
        IReadOnlyList<RequestHeader>? headers = null,
        RequestBodyType bodyType = RequestBodyType.None,
        string? body = null,
        RequestLimits? limits = null)
    {
        var errors = new List<FieldError>();
        var request = OutboundRequest.Create(method, Url(url), headers ?? [], bodyType, body, limits ?? _limits, errors);
        return (request, errors);
    }

    private static void AssertError(string field, string code, List<FieldError> errors) =>
        Assert.Contains(errors, e => e.Field == field && e.Code == code);

    [Theory]
    [InlineData("Host")]
    [InlineData("content-length")]
    [InlineData("Transfer-Encoding")]
    [InlineData("Connection")]
    [InlineData("Upgrade")]
    [InlineData("Keep-Alive")]
    [InlineData("TE")]
    [InlineData("Trailer")]
    [InlineData("Proxy-Authorization")]
    [InlineData("Proxy-Connection")]
    [InlineData("Sec-Fetch-Site")]
    [InlineData("Accept-Encoding")]
    [InlineData("Expect")]
    [InlineData("Forwarded")]
    [InlineData("X-Forwarded-For")]
    [InlineData("X-Forwarded-Host")]
    [InlineData("X-Forwarded-Proto")]
    [InlineData("X-Real-IP")]
    public void Hop_by_hop_and_dangerous_headers_are_refused(string name)
    {
        var (request, errors) = Create(headers: [new RequestHeader(name, "x", false)]);
        Assert.Null(request);
        AssertError("headers[0].name", ErrorCodes.ForbiddenHeader, errors);
    }

    [Theory]
    [InlineData("a\rb")]
    [InlineData("a\nb")]
    [InlineData("ä")]
    public void Header_values_are_printable_ascii_only(string value)
    {
        var (request, errors) = Create(headers: [new RequestHeader("X-A", value, false)]);
        Assert.Null(request);
        AssertError("headers[0].value", ErrorCodes.InvalidValue, errors);
    }

    [Fact]
    public void Too_many_headers_are_refused()
    {
        var (request, errors) = Create(headers: [.. Enumerable.Range(0, 4).Select(i => new RequestHeader($"X-{i}", "v", false))]);
        Assert.Null(request);
        AssertError("headers", ErrorCodes.TooMany, errors);
    }

    [Fact]
    public void Headers_that_are_too_large_together_are_refused()
    {
        var (request, errors) = Create(headers: [new RequestHeader("X-A", new string('a', 120), false), new RequestHeader("X-B", new string('b', 120), false)]);
        Assert.Null(request);
        AssertError("headers", ErrorCodes.TooLong, errors);
    }

    [Fact]
    public void A_name_is_used_once()
    {
        var (request, errors) = Create(headers: [new RequestHeader("X-A", "1", false), new RequestHeader("x-a", "2", false)]);
        Assert.Null(request);
        AssertError("headers[1].name", ErrorCodes.DuplicateName, errors);
    }

    [Theory]
    [InlineData(RequestMethod.GET)]
    [InlineData(RequestMethod.HEAD)]
    [InlineData(RequestMethod.OPTIONS)]
    public void Methods_without_a_body_refuse_one(RequestMethod method)
    {
        var (request, errors) = Create(method, bodyType: RequestBodyType.Text, body: "x");
        Assert.Null(request);
        AssertError("body", ErrorCodes.NotAllowedForMethod, errors);
    }

    [Fact]
    public void A_body_larger_than_the_limit_is_refused_in_bytes_not_characters()
    {
        Assert.NotNull(Create(RequestMethod.POST, bodyType: RequestBodyType.Text, body: new string('a', 16)).Request);
        var (request, errors) = Create(RequestMethod.POST, bodyType: RequestBodyType.Text, body: new string('ä', 9)); // 18 bytes
        Assert.Null(request);
        AssertError("body", ErrorCodes.TooLong, errors);
    }

    [Fact]
    public void The_url_limit_can_only_be_lower_than_the_one_of_monitors()
    {
        var (request, errors) = Create(url: "https://example.com/" + new string('a', 40), limits: _limits with { MaxUrlLength = 30 });
        Assert.Null(request);
        AssertError("url", ErrorCodes.TooLong, errors);
    }

    [Fact]
    public void Text_never_shows_the_url_headers_or_body()
    {
        var (request, _) = Create(
            RequestMethod.POST, "https://example.com/?token=abc", [new RequestHeader("Authorization", "Bearer abc", true)], RequestBodyType.Text, "abc");
        Assert.DoesNotContain("abc", request!.ToString(), StringComparison.Ordinal);
        Assert.DoesNotContain("abc", request.Headers[0].ToString(), StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("Authorization", true)]
    [InlineData("cookie", true)]
    [InlineData("X-Api-Key", true)]
    [InlineData("X-Auth-Token", true)]
    [InlineData("X-Client-Secret", true)]
    [InlineData("X-Password", true)]
    [InlineData("X-Session-Id", true)]
    [InlineData("api_key", true)]
    [InlineData("access-token", true)]
    [InlineData("Accept", false)]
    [InlineData("Content-Type", false)]
    [InlineData("X-Request-Id", false)]
    public void Secret_like_names(string name, bool secret) => Assert.Equal(secret, SecretNames.IsSecretLike(name));

    // ---- redirects

    [Fact]
    public void A_redirect_to_another_origin_drops_secrets_and_the_body_for_good()
    {
        var (request, _) = Create(
            RequestMethod.PUT,
            headers: [new RequestHeader("Authorization", "Bearer a", true), new RequestHeader("X-Custom", "c", true), new RequestHeader("Accept", "x", false)],
            bodyType: RequestBodyType.Text,
            body: "b");

        var other = request!.RedirectedTo(Url("https://other.example/"), 302);
        Assert.Equal(["Accept"], other.Headers.Select(h => h.Name));
        Assert.Null(other.Body);

        var back = other.RedirectedTo(Url("https://example.com/again"), 302);
        Assert.Equal(["Accept"], back.Headers.Select(h => h.Name));
    }

    [Fact]
    public void A_redirect_on_the_same_origin_keeps_secrets()
    {
        var (request, _) = Create(headers: [new RequestHeader("Authorization", "Bearer a", true)]);
        Assert.Single(request!.RedirectedTo(Url("https://example.com/next"), 301).Headers);
    }

    [Theory]
    [InlineData(RequestMethod.POST, 301, RequestMethod.GET)]
    [InlineData(RequestMethod.POST, 302, RequestMethod.GET)]
    [InlineData(RequestMethod.PUT, 303, RequestMethod.GET)]
    [InlineData(RequestMethod.DELETE, 303, RequestMethod.GET)]
    [InlineData(RequestMethod.HEAD, 303, RequestMethod.HEAD)]
    [InlineData(RequestMethod.PUT, 302, RequestMethod.PUT)]
    [InlineData(RequestMethod.POST, 307, RequestMethod.POST)]
    [InlineData(RequestMethod.PATCH, 308, RequestMethod.PATCH)]
    public void Redirects_change_the_method_like_browsers(RequestMethod method, int status, RequestMethod expected)
    {
        var (request, _) = Create(method, bodyType: method is RequestMethod.HEAD ? RequestBodyType.None : RequestBodyType.Text, body: method is RequestMethod.HEAD ? null : "b");
        var next = request!.RedirectedTo(Url("https://example.com/next"), status);
        Assert.Equal(expected, next.Method);
        Assert.Equal(expected == method && method is not RequestMethod.HEAD, next.Body is not null);
    }

    [Fact]
    public void A_307_or_308_to_another_origin_with_a_body_would_take_the_body_there()
    {
        var (request, _) = Create(RequestMethod.POST, bodyType: RequestBodyType.Text, body: "b");
        Assert.True(request!.WouldTakeBodyTo(Url("https://other.example/"), 307));
        Assert.True(request.WouldTakeBodyTo(Url("https://other.example/"), 308));
        Assert.False(request.WouldTakeBodyTo(Url("https://other.example/"), 302));
        Assert.False(request.WouldTakeBodyTo(Url("https://example.com/x"), 307));
    }
}
