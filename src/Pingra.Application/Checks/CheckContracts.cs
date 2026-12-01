using System.Net;
using Pingra.Domain.Checks;

namespace Pingra.Application.Checks;

public interface IDnsResolver
{
    /// <summary>The addresses of a name in the order to try them. Empty when the name does not exist or cannot be resolved.</summary>
    Task<IReadOnlyList<IPAddress>> ResolveAsync(string host, CancellationToken ct);
}

public interface ICheckExecutor
{
    /// <summary>
    /// Sends the request and reports every failure of the network or of the other side as a result. Throws only when
    /// <paramref name="ct"/> is cancelled.
    /// </summary>
    Task<CheckExchange> ExecuteAsync(CheckRequest request, CancellationToken ct);
}

/// <summary>Either an answer or the reason why there is none.</summary>
public sealed record CheckExchange
{
    private CheckExchange(CheckObservation? observation, CheckFailure? failure)
    {
        Observation = observation;
        Failure = failure;
    }

    public CheckObservation? Observation { get; }

    public CheckFailure? Failure { get; }

    public static CheckExchange Answered(CheckObservation observation) => new(observation, null);

    public static CheckExchange Failed(CheckErrorType type, string message) => Failed(new CheckFailure(type, message));

    public static CheckExchange Failed(CheckFailure failure) => new(null, failure);
}
