using System.Globalization;
using System.Text.Json;
using DotNet.Testcontainers.Builders;
using DotNet.Testcontainers.Containers;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Pingra.Application.Email;
using Pingra.Infrastructure;
using Pingra.Integration.Tests.Fixtures;

namespace Pingra.Integration.Tests.Contracts;

/// <summary>
/// What every IEmailSender must do. Runs against the fake that other tests rely on and against the real one, so the
/// fake cannot promise something that the real sender does not keep.
/// </summary>
public abstract class EmailSenderContract
{
    protected static CancellationToken Ct => TestContext.Current.CancellationToken;

    protected abstract IEmailSender Sender { get; }

    /// <summary>What arrived for an address, oldest first.</summary>
    protected abstract Task<IReadOnlyList<EmailMessage>> ReceivedAsync(string address);

    private static string NewAddress() => $"c{Guid.NewGuid():N}@example.com";

    private static EmailMessage Message(string to, string subject = "Subject", string text = "Text", string html = "<p>Html</p>") =>
        new(to, subject, text, html);

    private static string Lines(string body) => body.ReplaceLineEndings("\n").TrimEnd('\n');

    [Fact]
    public async Task Delivers_recipient_subject_and_both_bodies_unchanged()
    {
        var sent = Message(NewAddress(), "Grüße, 你好", "Hello Zoë,\n\nline two: 100 % <b>\n", "<p>Hello Zoë &amp; 你好</p>");

        await Sender.SendAsync(sent, Ct);

        var received = Assert.Single(await ReceivedAsync(sent.To));
        Assert.Equal(sent.To, received.To);
        Assert.Equal(sent.Subject, received.Subject);
        Assert.Equal(Lines(sent.TextBody), Lines(received.TextBody));
        Assert.Equal(Lines(sent.HtmlBody), Lines(received.HtmlBody));
    }

    [Fact]
    public async Task Keeps_long_links_in_one_piece()
    {
        var link = "http://localhost:4200/auth/confirm-email#token=" + new string('a', 200);
        var sent = Message(NewAddress(), text: $"Open: {link}\n", html: $"<a href=\"{link}\">Open</a>");

        await Sender.SendAsync(sent, Ct);

        var received = Assert.Single(await ReceivedAsync(sent.To));
        Assert.Contains(link, received.TextBody, StringComparison.Ordinal);
        Assert.Contains(link, received.HtmlBody, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Delivers_every_message_once_to_its_own_recipient()
    {
        var first = NewAddress();
        var second = NewAddress();

        await Sender.SendAsync(Message(first, "one"), Ct);
        await Sender.SendAsync(Message(first, "two"), Ct);
        await Sender.SendAsync(Message(second, "three"), Ct);

        Assert.Equal(["one", "two"], (await ReceivedAsync(first)).Select(m => m.Subject));
        Assert.Equal(["three"], (await ReceivedAsync(second)).Select(m => m.Subject));
    }

    [Fact]
    public async Task Finds_the_recipient_regardless_of_case()
    {
        var address = NewAddress();
        await Sender.SendAsync(Message(address.ToUpperInvariant()), Ct);
        Assert.Single(await ReceivedAsync(address));
    }

    [Fact]
    public async Task Can_be_used_in_parallel()
    {
        var address = NewAddress();
        await Task.WhenAll(Enumerable.Range(0, 10).Select(i => Sender.SendAsync(Message(address, $"{i}"), Ct)));
        Assert.Equal(10, (await ReceivedAsync(address)).Select(m => m.Subject).Distinct().Count());
    }

    [Fact]
    public async Task A_cancelled_token_stops_the_delivery()
    {
        var address = NewAddress();
        using var cancelled = new CancellationTokenSource();
        await cancelled.CancelAsync();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => Sender.SendAsync(Message(address), cancelled.Token));

        Assert.Empty(await ReceivedAsync(address));
    }
}

public sealed class FakeEmailSenderContract : EmailSenderContract
{
    private readonly FakeEmailSender _fake = new();

    protected override IEmailSender Sender => _fake;

    protected override Task<IReadOnlyList<EmailMessage>> ReceivedAsync(string address) => Task.FromResult(_fake.To(address));
}

public sealed class MailpitFixture : IAsyncLifetime
{
    private readonly IContainer _container = new ContainerBuilder("axllent/mailpit:v1.34")
        .WithPortBinding(1025, true)
        .WithPortBinding(8025, true)
        .WithWaitStrategy(Wait.ForUnixContainer().UntilHttpRequestIsSucceeded(r => r.ForPort(8025).ForPath("/readyz")))
        .Build();

    public string Host => _container.Hostname;

    public string SmtpPort => _container.GetMappedPublicPort(1025).ToString(CultureInfo.InvariantCulture);

    public Uri Api => new($"http://{Host}:{_container.GetMappedPublicPort(8025)}");

    public async ValueTask InitializeAsync() => await _container.StartAsync();

    public async ValueTask DisposeAsync() => await _container.DisposeAsync();
}

/// <summary>The real sender, read back through the HTTP API of Mailpit.</summary>
public sealed class SmtpEmailSenderContract(MailpitFixture mailpit)
    : EmailSenderContract, IClassFixture<MailpitFixture>, IAsyncDisposable
{
    private readonly ServiceProvider _services = new ServiceCollection()
        .AddLogging()
        .AddPingraEmail(new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["Email:Host"] = mailpit.Host,
            ["Email:Port"] = mailpit.SmtpPort,
            ["Email:Security"] = "None",
            ["Email:FromAddress"] = "no-reply@pingra.localhost",
        }).Build())
        .BuildServiceProvider();

    private readonly HttpClient _http = new() { BaseAddress = mailpit.Api };

    protected override IEmailSender Sender => _services.GetRequiredService<IEmailSender>();

    public async ValueTask DisposeAsync()
    {
        _http.Dispose();
        await _services.DisposeAsync();
    }

    protected override async Task<IReadOnlyList<EmailMessage>> ReceivedAsync(string address)
    {
        using var found = JsonDocument.Parse(
            await _http.GetStringAsync($"/api/v1/search?limit=100&query={Uri.EscapeDataString($"to:{address}")}", Ct));

        var messages = new List<EmailMessage>();
        foreach (var summary in found.RootElement.GetProperty("messages").EnumerateArray().Reverse())
        {
            using var message = JsonDocument.Parse(await _http.GetStringAsync($"/api/v1/message/{summary.GetProperty("ID").GetString()}", Ct));
            var root = message.RootElement;
            messages.Add(new EmailMessage(
                root.GetProperty("To")[0].GetProperty("Address").GetString()!,
                root.GetProperty("Subject").GetString()!,
                root.GetProperty("Text").GetString()!,
                root.GetProperty("HTML").GetString()!));
        }

        return messages;
    }
}
