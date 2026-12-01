using System.Text.Json;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Pingra.Application.Alerts;
using Pingra.Application.Checks;
using Pingra.Application.Email;
using Pingra.Application.Security;
using Pingra.Domain.Organizations;
using Pingra.Infrastructure.Checks;
using Pingra.Integration.Tests.Checks;
using Pingra.Integration.Tests.Fixtures;
using Pingra.Integration.Tests.Worker;

namespace Pingra.Integration.Tests.Alerts;

/// <summary>
/// The real API, both real loops of the Worker, the real executor and the real senders on one database. Only DNS, the
/// socket and the mail server are replaced.
/// </summary>
[Collection(AccountsCollection.Name)]
public sealed class AlertFlowTests(AccountsFixture fixture) : ChannelsTest(fixture)
{
    private static async Task UntilAsync(Func<Task<bool>> condition, string what)
    {
        var watch = System.Diagnostics.Stopwatch.StartNew();
        while (!await condition())
        {
            Assert.True(watch.Elapsed < TimeSpan.FromSeconds(10), what);
            await Task.Delay(50, Ct);
        }
    }

    private WorkerNode NewWorker(FakeEmailSender mails) => new(
        Fixture.Factory.DatabaseConnectionString,
        Fixture.Time,
        executor: null,
        new() { ["Checks:AllowedPrivateHosts:0"] = "localhost", ["Web:BaseUrl"] = "https://pingra.example" },
        Fixture.Factory.Services.GetRequiredService<ISecretProtector>(),
        configure: services => services
            .AddSingleton<IDnsResolver>(new FakeDnsResolver().Answer("localhost", "127.0.0.1"))
            .AddSingleton<IEndpointConnector>(new RecordingConnector())
            .AddSingleton<IEmailSender>(mails));

    [Fact]
    public async Task A_target_that_fails_and_recovers_leads_to_one_message_for_each_event_and_channel()
    {
        var (owner, org) = await NewProAsync();
        // What other tests of the collection left behind.
        await SqlAsync("UPDATE monitors SET is_paused = true");
        await SqlAsync("UPDATE alert_deliveries SET status = 'Dead'");
        var failing = false;
        await using var target = await TestServer.StartAsync(context =>
        {
            context.Response.StatusCode = failing ? 503 : 200;
            return Task.CompletedTask;
        });
        var sinkFailures = 1;
        await using var sink = await TestServer.StartAsync(context =>
        {
            context.Response.StatusCode = Interlocked.Decrement(ref sinkFailures) >= 0 ? 500 : 204;
            return Task.CompletedTask;
        });
        var hook = await CreateAsync(owner, org, Hook($"http://localhost:{sink.Port}/sink/secret-path?token=of-the-hook"));
        await CreateAsync(owner, org, new CreateChannelInput("Email", "Mail", owner.Email));
        var mails = new FakeEmailSender();
        await using var node = NewWorker(mails);
        await node.Runner.StartAsync(Ct);
        await node.Dispatcher.StartAsync(Ct);

        var monitor = $"{Root(org)}/{Id(await CreateAsync(org, owner, new(Valid("Shop", $"http://localhost:{target.Port}/ok?token=of-the-monitor"))
        {
            ["headers"] = new[] { new { name = "X-Token", value = "change_me-flow", isSecret = true } },
            ["failureThreshold"] = 2,
            ["recoveryThreshold"] = 2,
        }))}";
        async Task<int> Results() => (await GetAsync($"{monitor}/results", owner)).Json.GetProperty("totalCount").GetInt32();
        async Task CheckNow()
        {
            var before = await Results();
            Advance(11);
            await PostAsync($"{monitor}/check-now", user: owner);
            await UntilAsync(async () => await Results() > before, "The check did not arrive.");
        }

        Task<bool> Sent(int count) => Task.Run(async () =>
            (long)(await SqlAsync("SELECT count(*) FROM alert_deliveries WHERE organization_id = @o AND status = 'Sent'", ("o", org)))! == count);

        await UntilAsync(async () => await Results() == 1, "The first check did not arrive.");
        failing = true;
        await CheckNow();
        await Task.Delay(200, Ct);
        Assert.Empty(sink.Requests);
        await CheckNow();
        await UntilAsync(() => Sent(1), "The email was not sent.");
        await UntilAsync(() => Task.FromResult(sink.Requests.Count == 1), "The first attempt of the webhook did not arrive.");
        await CheckNow(); // still down: nobody is told again
        Advance(31); // the sink answered 500, so it is tried again
        await UntilAsync(() => Sent(2), "The webhook was not repeated.");

        failing = false;
        await CheckNow();
        await CheckNow();
        await UntilAsync(() => Sent(4), "The recovery was not sent.");
        await CheckNow();
        Advance(86_400);
        await Task.Delay(300, Ct);
        await node.Runner.StopAsync(Ct);
        await node.Dispatcher.StopAsync(Ct);

        var deliveries = (string)(await SqlAsync(
            """
            SELECT string_agg(c.type || ' ' || d.event || ' ' || d.status || ' ' || d.attempts, ', ' ORDER BY c.type, d.event)
            FROM alert_deliveries d JOIN alert_channels c ON c.id = d.channel_id WHERE d.organization_id = @o
            """,
            ("o", org)))!;
        Assert.Equal("Email Opened Sent 1, Email Resolved Sent 1, Webhook Opened Sent 2, Webhook Resolved Sent 1", deliveries);

        var requests = sink.Requests.ToList();
        Assert.Equal(["Opened", "Opened", "Resolved"], requests.Select(r => r.Headers["X-Pingra-Event"]));
        Assert.Equal(requests[0].Headers["X-Pingra-Delivery"], requests[1].Headers["X-Pingra-Delivery"]);
        Assert.Equal(requests[0].Body, requests[1].Body);
        Assert.NotEqual(requests[1].Headers["X-Pingra-Delivery"], requests[2].Headers["X-Pingra-Delivery"]);
        Assert.NotEqual(requests[0].Headers["X-Pingra-Signature"], requests[1].Headers["X-Pingra-Signature"]); // signed for its time
        Assert.All(requests, r =>
        {
            Assert.Equal("/sink/secret-path?token=of-the-hook", r.Path);
            Assert.Equal(WebhookLab.Sign(hook.SigningSecret!, r.Headers["X-Pingra-Timestamp"], r.Body), r.Headers["X-Pingra-Signature"]);
            using var json = JsonDocument.Parse(r.Body);
            Assert.Equal(r.Headers["X-Pingra-Delivery"], json.RootElement.GetProperty("deliveryId").GetString());
            Assert.Equal($"http://localhost:{target.Port}/ok", json.RootElement.GetProperty("monitor").GetProperty("url").GetString());
        });

        var mail = mails.To(owner.Email);
        Assert.Equal("[Pingra] Shop is DOWN", mail[0].Subject);
        Assert.StartsWith("[Pingra] Shop is back UP after ", mail[1].Subject, StringComparison.Ordinal);
        Assert.Equal(2, mail.Count);
        var incident = (Guid)(await SqlAsync("SELECT id FROM incidents WHERE organization_id = @o AND status = 'Resolved'", ("o", org)))!;
        Assert.All(mail, m => Assert.Contains($"/incidents/{incident}", m.TextBody, StringComparison.Ordinal));

        var payloads = (string)(await SqlAsync("SELECT string_agg(d::text, ' ') FROM alert_deliveries d WHERE organization_id = @o", ("o", org)))!;
        var logs = string.Join('\n', node.Logs.GetSnapshot().Select(l => l.Message + l.Exception));
        var everything = string.Join('\n', [payloads, logs, .. requests.Select(r => r.Body), .. mail.Select(m => m.TextBody + m.HtmlBody)]);
        Assert.All(
            new[] { "of-the-monitor", "of-the-hook", "secret-path", "change_me-flow", "X-Token", hook.SigningSecret! },
            s => Assert.DoesNotContain(s, everything, StringComparison.Ordinal));
        Assert.DoesNotContain(owner.Email, logs, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain(node.Logs.GetSnapshot(), l => l.Level >= LogLevel.Error);
    }

    [Fact]
    public async Task Messages_survive_their_channel_and_go_with_the_organization()
    {
        var (owner, org) = await NewProAsync();
        var channel = (await CreateAsync(owner, org, Hook())).Channel.Id;
        await SqlAsync(
            """
            INSERT INTO alert_deliveries (id, organization_id, channel_id, event, payload, status, attempts, next_attempt_at, created_at)
            VALUES (gen_random_uuid(), @o, @c, 'Test', '{}', 'Dead', 0, now(), now())
            """,
            ("o", org),
            ("c", channel));
        await RemoveAsync(owner, org, channel);
        Assert.Equal(1, await CountAsync("alert_deliveries", org));
        Assert.Equal(System.Net.HttpStatusCode.NoContent, (await DeleteAsync($"{Orgs}/{org}", owner)).Status);
        Assert.Equal(0, await CountAsync("alert_deliveries", org));
    }
}
