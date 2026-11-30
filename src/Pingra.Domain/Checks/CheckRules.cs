using Pingra.Domain.Monitors;

namespace Pingra.Domain.Checks;

/// <summary>What a monitor expects of an answer.</summary>
public sealed record CheckExpectations(MonitorMethod Method, ExpectedStatus Status, int? MaxResponseMs, string? BodyContains)
{
    /// <summary>Answers to HEAD have no body, so there is nothing to search (rows from before this was refused).</summary>
    public string? TextToFind => Method is MonitorMethod.HEAD ? null : BodyContains;

    public static CheckExpectations Of(Monitor monitor) =>
        new(monitor.Method, monitor.ExpectedStatus, monitor.MaxResponseMs, monitor.BodyContains);
}

/// <summary>One expectation. A new kind of expectation is a new class, existing ones stay as they are.</summary>
public interface ICheckRule
{
    /// <summary>Null when the answer is as expected, or when the monitor expects nothing of this kind.</summary>
    CheckFailure? Check(CheckExpectations expectations, CheckObservation observation);
}

public sealed class ExpectedStatusRule : ICheckRule
{
    public CheckFailure? Check(CheckExpectations expectations, CheckObservation observation) =>
        expectations.Status.Matches(observation.StatusCode)
            ? null
            : new CheckFailure(CheckErrorType.UnexpectedStatus, $"Status {observation.StatusCode}, expected {expectations.Status.Value}.");
}

public sealed class MaxResponseTimeRule : ICheckRule
{
    public CheckFailure? Check(CheckExpectations expectations, CheckObservation observation) =>
        observation.ResponseMs > expectations.MaxResponseMs
            ? new CheckFailure(
                CheckErrorType.TooSlow, $"The answer took {observation.ResponseMs} ms, allowed are {expectations.MaxResponseMs} ms.")
            : null;
}

public sealed class BodyContainsRule : ICheckRule
{
    public CheckFailure? Check(CheckExpectations expectations, CheckObservation observation) =>
        expectations.TextToFind is not { } text || observation.Body?.Contains(text, StringComparison.Ordinal) == true
            ? null
            : new CheckFailure(CheckErrorType.BodyMismatch, "The expected text was not found in the response.");
}

/// <summary>Applies the rules in order. The first one that fails is the result.</summary>
public sealed class CheckEvaluator(IEnumerable<ICheckRule> rules)
{
    private readonly IReadOnlyList<ICheckRule> _rules = [.. rules];

    public CheckOutcome Evaluate(CheckExpectations expectations, CheckObservation observation) => CheckOutcome.From(
        observation,
        _rules.Select(rule => rule.Check(expectations, observation)).FirstOrDefault(failure => failure is not null));
}
