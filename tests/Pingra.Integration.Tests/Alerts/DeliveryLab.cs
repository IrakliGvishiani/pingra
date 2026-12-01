using System.Collections.Concurrent;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Pingra.Application.Alerts;
using Pingra.Application.Email;
using Pingra.Domain.Alerts;
using Pingra.Integration.Tests.Fixtures;
using Pingra.Integration.Tests.Worker;
using Pingra.Worker.Alerts;

namespace Pingra.Integration.Tests.Alerts;

/// <summary>Answers at once, or what the test says. Counts what runs at the same time.</summary>
public sealed class FakeAlertSender(ChannelType channel = ChannelType.Webhook) : IAlertSender
{
    private int _running;

    public ChannelType Channel => channel;

    public ConcurrentQueue<OutgoingAlert> Sent { get; } = new();

    public int MaxParallel { get; private set; }

    public Func<OutgoingAlert, CancellationToken, Task<SendResult>> Answer { get; set; } = (_, _) => Task.FromResult(SendResult.Sent);

    public async Task<SendResult> SendAsync(OutgoingAlert alert, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        Sent.Enqueue(alert);
        lock (Sent)
        {
            MaxParallel = Math.Max(MaxParallel, ++_running);
        }

        try
        {
            return await Answer(alert, ct);
        }
        finally
        {
            lock (Sent)
            {
                _running--;
            }
        }
    }
}

/// <summary>Workers with a fake sender for webhooks, and the real one for email with a mail server in memory.</summary>
public abstract class DeliveryTest(PostgresFixture postgres) : IncidentTest(postgres)
{
    protected static readonly TimeSpan Lease = TimeSpan.FromSeconds(50);

    protected FakeAlertSender Sender { get; } = new();

    protected FakeEmailSender Emails { get; } = new();

    protected WorkerNode NewDispatcherNode(Dictionary<string, string?>? settings = null) => NewNode(settings, configure: services =>
    {
        services.RemoveAll<IAlertSender>();
        services.AddScoped<IAlertSender, EmailAlertSender>();
        services.AddSingleton<IAlertSender>(Sender);
        services.AddSingleton<IEmailSender>(Emails);
    });

    /// <summary>One due delivery for each channel: its monitor goes down.</summary>
    protected async Task<List<AlertDelivery>> NewDeliveriesAsync(int count = 1, Guid? organization = null)
    {
        for (var i = 0; i < count; i++)
        {
            await NewChannelAsync(organization: organization);
        }

        var monitor = await NewMonitorAsync(failures: 1, organization: organization);
        await CheckAsync(monitor, Down, organization);
        return await DeliveriesAsync(organization);
    }

    protected async Task<AlertDelivery> NewDeliveryAsync() => Assert.Single(await NewDeliveriesAsync());

    protected async Task<AlertDelivery> ReadDeliveryAsync(Guid id, Guid? organization = null) =>
        (await DeliveriesAsync(organization)).Single(d => d.Id == id);

    protected async Task<IReadOnlyList<ClaimedDelivery>> ClaimDeliveriesAsync(WorkerNode node, int limit = 100)
    {
        await using var scope = node.Services.CreateAsyncScope();
        return await scope.ServiceProvider.GetRequiredService<IDeliveryLeases>().ClaimAsync(node.Id, limit, Now, Lease, Ct);
    }

    protected async Task DeliverAsync(WorkerNode node, ClaimedDelivery claimed)
    {
        await using var scope = node.Services.CreateAsyncScope();
        await scope.ServiceProvider.GetRequiredService<DeliveryJob>().ExecuteAsync(claimed, Ct);
    }

    /// <summary>What one round of the loop does. Returns how many were due.</summary>
    protected async Task<int> DispatchAsync(WorkerNode node)
    {
        var claimed = await ClaimDeliveriesAsync(node);
        foreach (var delivery in claimed)
        {
            await DeliverAsync(node, delivery);
        }

        return claimed.Count;
    }

    protected Task WaitForAsync(DeliveryStatus status, int count) => WaitAsync(
        async () => await CountAsync($"alert_deliveries WHERE status = '{status}'") >= count, $"{count} deliveries did not become {status}");
}
