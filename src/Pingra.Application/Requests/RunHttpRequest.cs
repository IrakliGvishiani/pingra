using System.Globalization;
using Pingra.Application.Common;
using Pingra.Application.Organizations;
using Pingra.Domain.Common;
using Pingra.Domain.Organizations;
using Pingra.Domain.Requests;

namespace Pingra.Application.Requests;

/// <summary>Members and above, never an API key: the endpoints check it, and the use cases check it again.</summary>
internal static class RunnerAccess
{
    public static void Ensure(ICurrentTenant tenant, ICurrentApiKey apiKey)
    {
        if (apiKey.Caller is not null || tenant.Role is not { } role || !OrganizationPermissions.Can(role, OrganizationAction.RunRequests))
        {
            throw DomainException.Forbidden();
        }
    }
}

/// <summary>
/// Sends one request of a member (ADR 0023). Order: access, input, limit, the request itself without a transaction (it can take
/// seconds), then history and audit in one short transaction. Input that is refused takes nothing from the limit.
/// </summary>
public sealed class RunHttpRequest(
    ICurrentTenant tenant,
    ICurrentUser user,
    ICurrentApiKey apiKey,
    RunRequestReader reader,
    ICurrentPlan plans,
    IRunLimiter limiter,
    IRequestRunner runner,
    IRequestRuns runs,
    IUnitOfWork unitOfWork,
    AuditTrail audit,
    IRequestRunMetrics metrics,
    RequestRunnerLimits limits,
    TimeProvider time)
{
    public async Task<RunResponseDto> ExecuteAsync(RunRequestInput input, CancellationToken ct)
    {
        RunnerAccess.Ensure(tenant, apiKey);
        OutboundRequest request;
        try
        {
            request = reader.Read(input);
        }
        catch (DomainException)
        {
            metrics.Ran("invalid");
            throw;
        }

        var userId = user.RequireId();
        var plan = await plans.GetAsync(ct);
        var decision = await limiter.TakeAsync(userId, tenant.RequireId(), plan, ct);
        if (!decision.Allowed)
        {
            metrics.Ran(ErrorCodes.RateLimited);
            throw RateLimited(decision.RetryAfter);
        }

        var result = await runner.RunAsync(request, ct);
        metrics.Ran(result.Error?.Code ?? "response");

        var run = RequestRun.Record(
            request, userId, new RunSummary(result.StatusCode, result.Error?.Code, result.Timings.TotalMs), time.GetUtcNow(), limits.HistoryBodyBytes);

        // The answer is already there: a member who cancels now still gets the history entry and the audit.
        await unitOfWork.InTransactionAsync(
            async () =>
            {
                runs.Add(run);
                audit.Record("request.ran", "request_run", run.Id, Describe(request, result));
                await unitOfWork.SaveAsync(CancellationToken.None);
                await runs.TrimAsync(plan.RequestHistorySize, CancellationToken.None);
                return true;
            },
            CancellationToken.None);

        return new RunResponseDto(run.Id, result);
    }

    /// <summary>Method, host and outcome. Never the path, the query, headers or a body: they can carry credentials.</summary>
    private static string Describe(OutboundRequest request, RunResult result) => string.Create(
        CultureInfo.InvariantCulture,
        $"{request.Method} {new Uri(request.Url.Value).Authority} {result.StatusCode?.ToString(CultureInfo.InvariantCulture) ?? result.Error?.Code} {result.Timings.TotalMs} ms");

    private static DomainException RateLimited(TimeSpan retryAfter) =>
        new(ErrorKind.TooManyRequests, ErrorCodes.RateLimited, "Too many requests from the request runner. Try again later.")
        {
            Extensions = new Dictionary<string, object> { ["retryAfterSeconds"] = (int)Math.Max(1, Math.Ceiling(retryAfter.TotalSeconds)) },
        };
}
