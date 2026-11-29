using Pingra.Application.Security;
using Pingra.Domain.Common;
using Pingra.Domain.Monitors;

namespace Pingra.Application.Monitors;

/// <summary>The parts of reading a request that creating and updating a monitor have in common.</summary>
public sealed class MonitorInputReader(ISecretProtector protector)
{
    public static MonitorMethod? ReadMethod(string? value, List<FieldError> errors)
    {
        // By exact name only; Enum.TryParse alone would also accept numbers.
        if (Enum.TryParse<MonitorMethod>(value, out var method) && method.ToString() == value)
        {
            return method;
        }

        errors.Add(new FieldError("method", ErrorCodes.InvalidValue, "Must be one of GET, HEAD, POST."));
        return null;
    }

    /// <summary>The value, or the given default together with an error when null was sent.</summary>
    public static int ReadRequired(int? value, int fallback, string field, List<FieldError> errors)
    {
        if (value is null)
        {
            errors.Add(new FieldError(field, ErrorCodes.Required, "This field is required."));
        }

        return value ?? fallback;
    }

    /// <summary>Encrypts new secret values. Without errors the result can be handed to the monitor.</summary>
    public IReadOnlyList<MonitorHeader> ReadHeaders(
        IReadOnlyList<MonitorHeaderInput?> inputs, Monitor? existing, List<FieldError> errors)
    {
        if (inputs.Count > MonitorHeader.MaxCount)
        {
            errors.Add(new FieldError("headers", ErrorCodes.TooMany, $"At most {MonitorHeader.MaxCount} headers are allowed."));
            return [];
        }

        var names = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var headers = new List<MonitorHeader>();
        for (var i = 0; i < inputs.Count; i++)
        {
            var input = inputs[i] ?? new MonitorHeaderInput(null, null, null);
            var error = CheckName(input.Name, $"headers[{i}].name", names) ?? CheckValue(input, existing, $"headers[{i}].value");
            if (error is not null)
            {
                errors.Add(error);
            }
            else
            {
                headers.Add(Create(input, existing));
            }
        }

        return headers;
    }

    private static FieldError? CheckName(string? name, string field, HashSet<string> seen) =>
        MonitorHeader.CheckName(name, field)
        ?? (seen.Add(name!) ? null : new FieldError(field, ErrorCodes.DuplicateName, "This name is used more than once."));

    private static FieldError? CheckValue(MonitorHeaderInput input, Monitor? existing, string field)
    {
        if (input.IsSecret != true || !string.IsNullOrEmpty(input.Value))
        {
            return MonitorHeader.CheckValue(input.Value, field);
        }

        return StoredSecret(input.Name!, existing) is null
            ? new FieldError(field, ErrorCodes.SecretHeaderValueRequired, "A new secret header needs a value.")
            : null;
    }

    private MonitorHeader Create(MonitorHeaderInput input, Monitor? existing)
    {
        if (input.IsSecret != true)
        {
            return MonitorHeader.Plain(input.Name!, input.Value!);
        }

        return MonitorHeader.Secret(
            input.Name!,
            string.IsNullOrEmpty(input.Value) ? StoredSecret(input.Name!, existing)! : protector.Protect(input.Value));
    }

    private static ProtectedValue? StoredSecret(string name, Monitor? existing) => existing?.FindHeader(name)?.SecretValue;
}
