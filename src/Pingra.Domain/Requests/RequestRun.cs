using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Pingra.Domain.Common;
using Pingra.Domain.Organizations;

namespace Pingra.Domain.Requests;

/// <summary>A header of a stored run. <see cref="Value"/> is null when it was a secret: it is never stored (ADR 0023).</summary>
public sealed record StoredHeader(string Name, string? Value)
{
    public override string ToString() => Name;
}

/// <summary>What the history keeps of the outcome: a status or a stable error code, and the time it took.</summary>
public sealed record RunSummary(int? StatusCode, string? ErrorCode, int DurationMs);

/// <summary>
/// One run of the request runner in the history of an organization. Every member who may run requests sees it, so it keeps the
/// request without secret values: secret headers keep only their name, secret query parameters and form or JSON fields become
/// <see cref="Redacted"/>. The answer of the other side is never stored, only its status.
/// </summary>
public sealed class RequestRun : ITenantEntity
{
    public const string Redacted = "***";

    private List<StoredHeader> _headers = [];

    private RequestRun()
    {
    }

    public Guid Id { get; private set; }

    public Guid OrganizationId { get; private set; }

    /// <summary>The member who ran it. No foreign key: the history outlives a member who left.</summary>
    public Guid UserId { get; private set; }

    public RequestMethod Method { get; private set; }

    /// <summary>The URL with the values of secret query parameters replaced.</summary>
    public string Url { get; private set; } = string.Empty;

    public IReadOnlyList<StoredHeader> Headers => _headers;

    public RequestBodyType BodyType { get; private set; }

    /// <summary>Null without a body, or when it was larger than the history keeps (<see cref="BodyOmitted"/>).</summary>
    public string? Body { get; private set; }

    public bool BodyOmitted { get; private set; }

    public int? StatusCode { get; private set; }

    public string? ErrorCode { get; private set; }

    public int DurationMs { get; private set; }

    public DateTimeOffset RanAt { get; private set; }

    public static RequestRun Record(OutboundRequest request, Guid userId, RunSummary outcome, DateTimeOffset now, int maxStoredBodyBytes)
    {
        var body = request.Body is null ? null : RedactBody(request.BodyType, request.Body);
        var omitted = request.Body is not null && (body is null || Encoding.UTF8.GetByteCount(body) > maxStoredBodyBytes);
        return new RequestRun
        {
            Id = Guid.CreateVersion7(now),
            UserId = userId,
            Method = request.Method,
            Url = RedactQuery(request.Url.Value),
            _headers = [.. request.Headers.Select(h => new StoredHeader(h.Name, h.StaysWithOrigin ? null : h.Value))],
            BodyType = request.BodyType,
            Body = omitted ? null : body,
            BodyOmitted = omitted,
            StatusCode = outcome.StatusCode,
            ErrorCode = outcome.ErrorCode,
            DurationMs = outcome.DurationMs,
            RanAt = now,
        };
    }

    /// <summary>Whether a stored query or form value was replaced, so that converting it into a monitor can leave it out.</summary>
    /// <summary>Whoever ran it may delete it, if they may still run requests; Owners and Admins may delete any run.</summary>
    public bool CanBeDeletedBy(Guid userId, OrganizationRole role) =>
        OrganizationPermissions.Can(role, OrganizationAction.ManageRequestHistory)
        || (userId == UserId && OrganizationPermissions.Can(role, OrganizationAction.RunRequests));

    public static bool IsRedacted(string name, string value) => value == Redacted && SecretNames.IsSecretLike(name);

    /// <summary>URL and body can contain anything the member typed.</summary>
    public override string ToString() => $"{nameof(RequestRun)} {Id}";

    private static string RedactQuery(string url)
    {
        var start = url.IndexOf('?', StringComparison.Ordinal);
        return start < 0 ? url : url[..(start + 1)] + RedactPairs(url[(start + 1)..]);
    }

    private static string? RedactBody(RequestBodyType type, string body) => type switch
    {
        RequestBodyType.Form => RedactPairs(body),
        RequestBodyType.Json => RedactJson(body),
        _ => body,
    };

    /// <summary>"a=1&amp;token=x" with the values of secret names replaced; the names stay as they were written.</summary>
    private static string RedactPairs(string pairs) => string.Join('&', pairs.Split('&').Select(pair =>
    {
        var equals = pair.IndexOf('=', StringComparison.Ordinal);
        var name = Uri.UnescapeDataString((equals < 0 ? pair : pair[..equals]).Replace('+', ' '));
        return equals >= 0 && SecretNames.IsSecretLike(name) ? $"{pair[..equals]}={Redacted}" : pair;
    }));

    /// <summary>Every property with a secret name, at any depth, keeps its name and loses its value. Invalid JSON is not stored.</summary>
    private static string? RedactJson(string json)
    {
        try
        {
            var root = JsonNode.Parse(json);
            Redact(root);
            return root?.ToJsonString() ?? "null";
        }
        catch (JsonException)
        {
            return null;
        }
    }

    private static void Redact(JsonNode? node)
    {
        switch (node)
        {
            case JsonObject obj:
                foreach (var name in obj.Select(p => p.Key).ToList())
                {
                    if (SecretNames.IsSecretLike(name))
                    {
                        obj[name] = Redacted;
                    }
                    else
                    {
                        Redact(obj[name]);
                    }
                }

                break;
            case JsonArray array:
                foreach (var item in array)
                {
                    Redact(item);
                }

                break;
        }
    }
}
