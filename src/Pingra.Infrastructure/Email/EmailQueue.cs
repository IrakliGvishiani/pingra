using System.Threading.Channels;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Pingra.Application.Email;

namespace Pingra.Infrastructure.Email;

/// <summary>
/// In-memory queue. Jobs that are still queued when the process crashes are lost: account emails can be requested
/// again and invitations can be revoked and resent. The durable outbox for alerts arrives in phase 4 (ADR 0004).
/// </summary>
internal sealed partial class EmailQueue(ILogger<EmailQueue> logger) : IEmailQueue
{
    private readonly Channel<EmailJob> _channel = Channel.CreateBounded<EmailJob>(
        new BoundedChannelOptions(1000) { SingleReader = true, FullMode = BoundedChannelFullMode.Wait });

    public ChannelReader<EmailJob> Reader => _channel.Reader;

    public void Enqueue(EmailJob job)
    {
        // Never blocks the request: waiting would be observable from outside.
        if (!_channel.Writer.TryWrite(job))
        {
            LogDropped(logger, job.GetType().Name);
        }
    }

    public void Complete() => _channel.Writer.TryComplete();

    [LoggerMessage(EventId = 2100, Level = LogLevel.Error, Message = "Email queue is full or closed, dropped a {Job} job")]
    private static partial void LogDropped(ILogger logger, string job);
}

internal sealed partial class EmailQueueService(
    EmailQueue queue, IServiceScopeFactory scopes, ILogger<EmailQueueService> logger) : BackgroundService
{
    private const int Attempts = 3;

    /// <summary>Lets queued jobs finish within the host's shutdown timeout.</summary>
    public override async Task StopAsync(CancellationToken cancellationToken)
    {
        queue.Complete();
        if (ExecuteTask is { } running)
        {
            await Task.WhenAny(running, Task.Delay(Timeout.Infinite, cancellationToken));
        }

        await base.StopAsync(cancellationToken);
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        await foreach (var job in queue.Reader.ReadAllAsync(stoppingToken))
        {
            await HandleAsync(job, stoppingToken);
        }
    }

    private async Task HandleAsync(EmailJob job, CancellationToken ct)
    {
        for (var attempt = 1; attempt <= Attempts; attempt++)
        {
            try
            {
                await using var scope = scopes.CreateAsyncScope();
                await scope.ServiceProvider.GetRequiredService<EmailJobHandler>().HandleAsync(job, ct);
                return;
            }
            catch (Exception ex) when (!ct.IsCancellationRequested)
            {
                LogFailed(logger, ex, job.GetType().Name, attempt, Attempts);
                if (attempt < Attempts)
                {
                    await Task.Delay(TimeSpan.FromSeconds(attempt), ct);
                }
            }
        }
    }

    [LoggerMessage(EventId = 2101, Level = LogLevel.Error, Message = "Sending a {Job} email failed (attempt {Attempt} of {Attempts})")]
    private static partial void LogFailed(ILogger logger, Exception exception, string job, int attempt, int attempts);
}
