using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Pingra.Application.Alerts;
using Pingra.Application.Email;
using Pingra.Domain.Alerts;
using Pingra.Domain.Monitors;
using Pingra.Infrastructure;
using Pingra.Integration.Tests.Alerts;
using Pingra.Integration.Tests.Checks;
using Pingra.Integration.Tests.Fixtures;

namespace Pingra.Integration.Tests.Contracts;

/// <summary>What the dispatcher relies on, for the real senders and for the fake one.</summary>
public abstract class AlertSenderContract
{
    protected static CancellationToken Ct => TestContext.Current.CancellationToken;

    protected abstract ChannelType Channel { get; }

    /// <summary>A sender whose other side accepts, and a message for it.</summary>
    protected abstract Task<(IAlertSender Sender, OutgoingAlert Alert)> WorkingAsync();

    /// <summary>A sender whose other side refuses or cannot be reached.</summary>
    protected abstract Task<(IAlertSender Sender, OutgoingAlert Alert)> BrokenAsync();

    /// <summary>A sender whose other side never answers.</summary>
    protected abstract Task<(IAlertSender Sender, OutgoingAlert Alert)> SilentAsync();

    protected static string NewPayload() => AlertPayload.Write(
        Guid.CreateVersion7(), AlertEvent.Test, null, null, new OrganizationLabel(Guid.CreateVersion7(), "Org", "org"), DateTimeOffset.UtcNow);

    protected static OutgoingAlert NewAlert(AlertRecipient recipient) =>
        new(Guid.CreateVersion7(), AlertEvent.Test, NewPayload(), recipient);

    [Fact]
    public async Task Says_which_channel_it_is_for()
    {
        var (sender, alert) = await WorkingAsync();
        Assert.Equal((Channel, Channel), (sender.Channel, alert.Recipient.Channel));
    }

    [Fact]
    public async Task Success()
    {
        var (sender, alert) = await WorkingAsync();
        Assert.Equal(SendResult.Sent, await sender.SendAsync(alert, Ct));
        Assert.Equal(SendResult.Sent, await sender.SendAsync(alert, Ct)); // a repeat is not refused
    }

    [Fact]
    public async Task A_failure_is_a_result_with_a_reason_and_not_an_exception()
    {
        var (sender, alert) = await BrokenAsync();
        var result = await sender.SendAsync(alert, Ct);
        Assert.Equal(SendStatus.Failed, result.Status);
        Assert.Matches("^[a-z0-9_]+$", result.Reason);
    }

    [Fact]
    public async Task A_cancelled_token_sends_nothing()
    {
        var (sender, alert) = await WorkingAsync();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => sender.SendAsync(alert, new CancellationToken(true)));
    }

    [Fact]
    public async Task Cancelling_ends_a_running_attempt_with_a_cancellation()
    {
        var (sender, alert) = await SilentAsync();
        using var cancel = new CancellationTokenSource(300);
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => sender.SendAsync(alert, cancel.Token).WaitAsync(TimeSpan.FromSeconds(8), Ct));
        Assert.True(cancel.IsCancellationRequested);
    }
}

public sealed class FakeAlertSenderContract : AlertSenderContract
{
    protected override ChannelType Channel => ChannelType.Webhook;

    private static Task<(IAlertSender, OutgoingAlert)> New(Func<OutgoingAlert, CancellationToken, Task<SendResult>> answer) =>
        Task.FromResult<(IAlertSender, OutgoingAlert)>((
            new FakeAlertSender { Answer = answer }, NewAlert(new AlertRecipient(ChannelType.Webhook, null, new ProtectedValue("a"), new ProtectedValue("b")))));

    protected override Task<(IAlertSender Sender, OutgoingAlert Alert)> WorkingAsync() => New((_, _) => Task.FromResult(SendResult.Sent));

    protected override Task<(IAlertSender Sender, OutgoingAlert Alert)> BrokenAsync() => New((_, _) => Task.FromResult(SendResult.Failed("status_500")));

    protected override Task<(IAlertSender Sender, OutgoingAlert Alert)> SilentAsync() => New(async (_, ct) =>
    {
        await Task.Delay(Timeout.Infinite, ct);
        return SendResult.Sent;
    });
}

public sealed class WebhookAlertSenderContract : AlertSenderContract, IAsyncDisposable
{
    private readonly WebhookLab _lab = new();

    protected override ChannelType Channel => ChannelType.Webhook;

    public ValueTask DisposeAsync() => _lab.DisposeAsync();

    private async Task<(IAlertSender, OutgoingAlert)> NewAsync(RequestDelegate handler)
    {
        var server = await _lab.ServeAsync(handler);
        return (_lab.Sender, _lab.Alert($"http://localhost:{server.Port}/"));
    }

    protected override Task<(IAlertSender Sender, OutgoingAlert Alert)> WorkingAsync() => NewAsync(_ => Task.CompletedTask);

    protected override Task<(IAlertSender Sender, OutgoingAlert Alert)> BrokenAsync() => NewAsync(context =>
    {
        context.Response.StatusCode = 500;
        return Task.CompletedTask;
    });

    protected override Task<(IAlertSender Sender, OutgoingAlert Alert)> SilentAsync() =>
        NewAsync(context => Task.Delay(Timeout.Infinite, context.RequestAborted));
}

/// <summary>Everybody is a member.</summary>
internal sealed class OpenDirectory : IMemberDirectory
{
    public Task<bool> IsConfirmedMemberAsync(string normalizedEmail, CancellationToken ct) => Task.FromResult(true);

    public Task<string?> FindManagerAddressAsync(Guid userId, CancellationToken ct) => Task.FromResult<string?>(null);
}

/// <summary>The real sender for email on top of the fake mail server.</summary>
public sealed class EmailAlertSenderContract : AlertSenderContract
{
    private sealed class Mails(Func<CancellationToken, Task> send) : IEmailSender
    {
        public Task SendAsync(EmailMessage message, CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            return send(cancellationToken);
        }
    }

    protected override ChannelType Channel => ChannelType.Email;

    private static Task<(IAlertSender, OutgoingAlert)> New(Func<CancellationToken, Task> send) => Task.FromResult<(IAlertSender, OutgoingAlert)>((
        new EmailAlertSender(new Mails(send), new OpenDirectory(), new AlertEmail(new WebOptions())), NewAlert(AlertRecipient.Email("bob@example.com"))));

    protected override Task<(IAlertSender Sender, OutgoingAlert Alert)> WorkingAsync() => New(_ => Task.CompletedTask);

    protected override Task<(IAlertSender Sender, OutgoingAlert Alert)> BrokenAsync() =>
        New(_ => throw new InvalidOperationException("550 bob@example.com does not exist"));

    protected override Task<(IAlertSender Sender, OutgoingAlert Alert)> SilentAsync() => New(ct => Task.Delay(Timeout.Infinite, ct));
}

/// <summary>The real sender for email with MailKit and a real mail server.</summary>
public sealed class SmtpAlertSenderContract(MailpitFixture mailpit) : AlertSenderContract, IClassFixture<MailpitFixture>, IAsyncDisposable
{
    private readonly List<ServiceProvider> _services = [];
    private System.Net.Sockets.TcpListener? _silent;

    protected override ChannelType Channel => ChannelType.Email;

    public async ValueTask DisposeAsync()
    {
        _silent?.Dispose();
        foreach (var services in _services)
        {
            await services.DisposeAsync();
        }
    }

    private Task<(IAlertSender, OutgoingAlert)> NewAsync(string host, string port, string address = "bob@example.com")
    {
        var services = new ServiceCollection()
            .AddPingraEmailSending(new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["Email:Host"] = host,
                ["Email:Port"] = port,
                ["Email:Security"] = "None",
                ["Email:FromAddress"] = "no-reply@pingra.localhost",
            }).Build())
            .BuildServiceProvider();
        _services.Add(services);
        var sender = new EmailAlertSender(services.GetRequiredService<IEmailSender>(), new OpenDirectory(), new AlertEmail(new WebOptions()));
        return Task.FromResult<(IAlertSender, OutgoingAlert)>((sender, NewAlert(AlertRecipient.Email(address))));
    }

    private static int FreePort()
    {
        using var listener = new System.Net.Sockets.TcpListener(System.Net.IPAddress.Loopback, 0);
        listener.Start();
        return ((System.Net.IPEndPoint)listener.LocalEndpoint).Port;
    }

    protected override Task<(IAlertSender Sender, OutgoingAlert Alert)> WorkingAsync() => NewAsync(mailpit.Host, mailpit.SmtpPort);

    protected override Task<(IAlertSender Sender, OutgoingAlert Alert)> BrokenAsync() =>
        NewAsync("127.0.0.1", FreePort().ToString(System.Globalization.CultureInfo.InvariantCulture));

    /// <summary>Accepts connections and never says anything.</summary>
    protected override Task<(IAlertSender Sender, OutgoingAlert Alert)> SilentAsync()
    {
        _silent = new System.Net.Sockets.TcpListener(System.Net.IPAddress.Loopback, 0);
        _silent.Start();
        return NewAsync("127.0.0.1", ((System.Net.IPEndPoint)_silent.LocalEndpoint).Port.ToString(System.Globalization.CultureInfo.InvariantCulture));
    }

    [Fact]
    public async Task The_message_arrives_as_text_and_html()
    {
        var address = $"a{Guid.NewGuid():N}@example.com";
        var (sender, alert) = await NewAsync(mailpit.Host, mailpit.SmtpPort, address);
        Assert.Equal(SendResult.Sent, await sender.SendAsync(alert, Ct));

        using var http = new HttpClient { BaseAddress = mailpit.Api };
        using var found = System.Text.Json.JsonDocument.Parse(await http.GetStringAsync($"/api/v1/search?query={Uri.EscapeDataString($"to:{address}")}", Ct));
        var id = Assert.Single(found.RootElement.GetProperty("messages").EnumerateArray()).GetProperty("ID").GetString();
        using var message = System.Text.Json.JsonDocument.Parse(await http.GetStringAsync($"/api/v1/message/{id}", Ct));
        Assert.Equal("[Pingra] Test message", message.RootElement.GetProperty("Subject").GetString());
        Assert.Contains("Organization: Org", message.RootElement.GetProperty("Text").GetString(), StringComparison.Ordinal);
        Assert.Contains("<td>Org</td>", message.RootElement.GetProperty("HTML").GetString(), StringComparison.Ordinal);
    }
}
