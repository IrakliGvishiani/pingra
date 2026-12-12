namespace Pingra.Domain.Common;

public enum ErrorKind
{
    Validation,
    Unauthorized,
    Forbidden,
    NotFound,
    Conflict,
    TooManyRequests,
}

/// <summary>One invalid input field. Clients rely on <see cref="Code"/>, never on the message.</summary>
public sealed record FieldError(string Field, string Code, string Message);

/// <summary>
/// An expected failure of a business rule. <see cref="Code"/> is a stable part of the API contract.
/// </summary>
public sealed class DomainException : Exception
{
    public DomainException(ErrorKind kind, string code, string message)
        : base(message)
    {
        Kind = kind;
        Code = code;
    }

    private DomainException(IReadOnlyList<FieldError> errors)
        : this(ErrorKind.Validation, ErrorCodes.ValidationFailed, "One or more fields are invalid.") => Errors = errors;

    public ErrorKind Kind { get; }

    public string Code { get; }

    public IReadOnlyList<FieldError> Errors { get; } = [];

    /// <summary>Additional facts for the client, for example a limit. Never secrets.</summary>
    public IReadOnlyDictionary<string, object> Extensions { get; init; } = new Dictionary<string, object>();

    public static DomainException Invalid(params IReadOnlyList<FieldError> errors) => new(errors);

    public static DomainException Forbidden() =>
        new(ErrorKind.Forbidden, ErrorCodes.Forbidden, "Your role does not allow this action.");

    public static DomainException NotFound(string code, string message) => new(ErrorKind.NotFound, code, message);

    public static DomainException Conflict(string code, string message) => new(ErrorKind.Conflict, code, message);
}
