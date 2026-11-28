using System.Text.Json;
using DotNet.Testcontainers.Builders;
using DotNet.Testcontainers.Containers;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Pingra.Application.Email;
using Pingra.Infrastructure;

namespace Pingra.Integration.Tests.Email;

/// <summary>The real MailKit sender and queue against a real SMTP server (Mailpit, as in docker-compose.yml).</summary>
public sealed class SmtpDeliveryTests : IAsyncLifetime
{
    private readonly IContainer _mailpit = new ContainerBuilder("axllent/mailpit:v1.34")
        .WithPortBinding(1025, true)
        .WithPortBinding(8025, true)
        .WithWaitStrategy(Wait.ForUnixContainer().UntilHttpRequestIsSucceeded(r => r.ForPort(8025).ForPath("/readyz")))
        .Build();

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    public async ValueTask InitializeAsync() => await _mailpit.StartAsync();

    public async ValueTask DisposeAsync() => await _mailpit.DisposeAsync();

    [Fact]
    public async Task Text_and_html_arrive_with_the_configured_sender()
    {
        await using var services = new ServiceCollection()
            .AddLogging()
            .AddPingraEmail(new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["Email:Host"] = _mailpit.Hostname,
                ["Email:Port"] = _mailpit.GetMappedPublicPort(1025).ToString(System.Globalization.CultureInfo.InvariantCulture),
                ["Email:Security"] = "None",
                ["Email:FromAddress"] = "no-reply@pingra.localhost",
            }).Build())
            .BuildServiceProvider();

        await services.GetRequiredService<IEmailSender>().SendAsync(
            services.GetRequiredService<EmailTemplates>().Confirm("bob@example.com", "Bob Ünïcode", "tok-1"), Ct);

        using var http = new HttpClient { BaseAddress = new Uri($"http://{_mailpit.Hostname}:{_mailpit.GetMappedPublicPort(8025)}") };
        using var message = JsonDocument.Parse(await http.GetStringAsync("/api/v1/message/latest", Ct));
        var root = message.RootElement;
        Assert.Equal("no-reply@pingra.localhost", root.GetProperty("From").GetProperty("Address").GetString());
        Assert.Equal("bob@example.com", root.GetProperty("To")[0].GetProperty("Address").GetString());
        Assert.Contains("Bob Ünïcode", root.GetProperty("Text").GetString(), StringComparison.Ordinal);
        Assert.Contains("#token=tok-1", root.GetProperty("HTML").GetString(), StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_server_without_TLS_is_refused_when_StartTls_is_configured()
    {
        await using var services = new ServiceCollection()
            .AddLogging()
            .AddPingraEmail(new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["Email:Host"] = _mailpit.Hostname,
                ["Email:Port"] = _mailpit.GetMappedPublicPort(1025).ToString(System.Globalization.CultureInfo.InvariantCulture),
                ["Email:FromAddress"] = "no-reply@pingra.localhost",
            }).Build())
            .BuildServiceProvider();

        await Assert.ThrowsAnyAsync<Exception>(() => services.GetRequiredService<IEmailSender>().SendAsync(
            services.GetRequiredService<EmailTemplates>().Confirm("bob@example.com", "Bob", "tok-2"), Ct));

        using var http = new HttpClient { BaseAddress = new Uri($"http://{_mailpit.Hostname}:{_mailpit.GetMappedPublicPort(8025)}") };
        Assert.Contains("\"total\":0", await http.GetStringAsync("/api/v1/messages", Ct), StringComparison.Ordinal);
    }
}
