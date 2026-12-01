using Microsoft.Extensions.Logging;
using Pingra.Application.Security;
using Pingra.Domain.Checks;
using Pingra.Domain.Monitors;

namespace Pingra.Application.Checks;

/// <summary>Checks a monitor once. Changes nothing: what the outcome means for the monitor is decided when it is recorded.</summary>
public sealed partial class RunCheck(
    ISecretProtector protector, ICheckExecutor executor, CheckEvaluator evaluator, ILogger<RunCheck> logger)
{
    public async Task<CheckOutcome> ExecuteAsync(Monitor monitor, CancellationToken ct)
    {
        var expectations = CheckExpectations.Of(monitor);
        if (expectations.BodyContains is not null && expectations.TextToFind is null)
        {
            LogTextIgnored(logger, monitor.Id);
        }

        List<CheckHeader> headers;
        try
        {
            headers = [.. monitor.Headers.Select(Read)];
        }
        catch (SecretUnreadableException)
        {
            return CheckOutcome.Failed(new CheckFailure(
                CheckErrorType.ConfigurationError, "Pingra could not read the monitor's secret settings. Re-enter the secret headers."));
        }

        var exchange = await executor.ExecuteAsync(
            new CheckRequest(
                monitor.Url, monitor.Method, headers, monitor.Body, expectations, TimeSpan.FromSeconds(monitor.TimeoutSeconds)),
            ct);
        return exchange.Observation is { } observation
            ? evaluator.Evaluate(expectations, observation)
            : CheckOutcome.Failed(exchange.Failure!);
    }

    private CheckHeader Read(MonitorHeader header) => header.SecretValue is { } secret
        ? new CheckHeader(header.Name, protector.Unprotect(secret), true)
        : new CheckHeader(header.Name, header.PlainValue!, false);

    [LoggerMessage(EventId = 1100, Level = LogLevel.Warning,
        Message = "Monitor {MonitorId} expects a text in the answer to HEAD. It is ignored, such answers have no body")]
    private static partial void LogTextIgnored(ILogger logger, Guid monitorId);
}
