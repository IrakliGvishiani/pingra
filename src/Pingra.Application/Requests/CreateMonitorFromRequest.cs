using Pingra.Application.Common;
using Pingra.Application.Monitors;
using Pingra.Domain.Common;

namespace Pingra.Application.Requests;

/// <summary>A monitor and the parts of the request it did not get.</summary>
public sealed record MonitorFromRequestDto(MonitorDto Monitor, IReadOnlyList<NotConverted> NotConverted);

/// <summary>
/// Turns a run of the history or a request definition into a monitor. <see cref="MonitorCreation"/> does the rest, as for <see cref="CreateMonitor"/>, with every rule of
/// monitors: role, plan limit and interval, URL syntax, header rules and the encryption of secret values. Where the monitor may
/// connect is decided by the SSRF guard when it is checked, as for every monitor.
/// </summary>
public sealed class CreateMonitorFromRequest(
    ICurrentTenant tenant, ICurrentApiKey apiKey, RunRequestReader reader, IRequestRuns runs, MonitorCreation creation)
{
    public async Task<MonitorFromRequestDto> ExecuteAsync(CreateMonitorFromRequestInput input, CancellationToken ct)
    {
        RunnerAccess.Ensure(tenant, apiKey);
        if ((input.HistoryId is null) == (input.Request is null))
        {
            throw DomainException.Invalid(new FieldError("request", ErrorCodes.SourceRequired, "Send either historyId or request."));
        }

        var conversion = input.HistoryId is { } id
            ? RequestToMonitor.From(await runs.FindAsync(id, ct) ?? throw GetRequestRun.NotFound(), input.Name, input.IntervalSeconds)
            : RequestToMonitor.From(reader.Read(input.Request!), input.Name, input.IntervalSeconds);
        return new MonitorFromRequestDto(await creation.CreateAsync(conversion.Input, ct), conversion.NotConverted);
    }
}
