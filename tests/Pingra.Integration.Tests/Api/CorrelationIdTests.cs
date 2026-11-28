using Pingra.Api.Diagnostics;
using Pingra.Integration.Tests.Fixtures;

namespace Pingra.Integration.Tests.Api;

[Collection(ApiCollection.Name)]
public sealed class CorrelationIdTests(ApiFixture fixture)
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task A_valid_incoming_correlation_id_is_echoed()
    {
        await using var factory = await fixture.CreateFactoryAsync();
        using var client = factory.CreateClient();
        using var request = new HttpRequestMessage(HttpMethod.Get, "/health/live");
        request.Headers.Add(CorrelationIdMiddleware.HeaderName, "abc-123");

        var response = await client.SendAsync(request, Ct);

        Assert.Equal("abc-123", response.Headers.GetValues(CorrelationIdMiddleware.HeaderName).Single());
    }

    [Fact]
    public async Task A_correlation_id_is_generated_when_none_is_sent()
    {
        await using var factory = await fixture.CreateFactoryAsync();
        using var client = factory.CreateClient();

        var response = await client.GetAsync("/health/live", Ct);

        var id = response.Headers.GetValues(CorrelationIdMiddleware.HeaderName).Single();
        Assert.True(CorrelationIdMiddleware.IsValid(id));
    }

    [Theory]
    [InlineData("")]
    [InlineData("has space")]
    [InlineData("new\nline")]
    [InlineData("<script>")]
    [InlineData("an-id-that-is-much-too-long-0123456789-0123456789-0123456789-0123456789")]
    public void Unsafe_values_are_rejected(string value)
    {
        Assert.False(CorrelationIdMiddleware.IsValid(value));
    }

    [Fact]
    public async Task An_unsafe_incoming_correlation_id_is_replaced()
    {
        await using var factory = await fixture.CreateFactoryAsync();
        using var client = factory.CreateClient();
        using var request = new HttpRequestMessage(HttpMethod.Get, "/health/live");
        request.Headers.TryAddWithoutValidation(CorrelationIdMiddleware.HeaderName, "<script>");

        var response = await client.SendAsync(request, Ct);

        var id = response.Headers.GetValues(CorrelationIdMiddleware.HeaderName).Single();
        Assert.NotEqual("<script>", id);
        Assert.True(CorrelationIdMiddleware.IsValid(id));
    }
}
