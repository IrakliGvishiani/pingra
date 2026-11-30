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

    /// <summary>Method and expected text belong to different value objects, so they are compared when both are known.</summary>
    public static void CheckMethod(MonitorTarget? target, MonitorExpectations? expectations, List<FieldError> errors)
    {
        if (target is not null && expectations is not null
            && MonitorExpectations.CheckMethod(target.Method, expectations.BodyContains) is { } error)
        {
            errors.Add(error);
        }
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

    /// <summary>For a change that keeps no secrets and does not bring new ones: one error for each stored secret.</summary>
    public static void RequireSecrets(Monitor monitor, List<FieldError> errors) =>
        errors.AddRange(monitor.Headers.Index().Where(h => h.Item.IsSecret).Select(h => SecretRequired($"headers[{h.Index}].value")));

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
            ? SecretRequired(field)
            : null;
    }

    private static FieldError SecretRequired(string field) =>
        new(field, ErrorCodes.SecretHeaderValueRequired, "Enter the value of this secret header.");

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
