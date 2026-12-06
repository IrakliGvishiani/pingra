using System.Diagnostics.Metrics;

namespace Pingra.Api.Auth;

/// <summary>Meter "Pingra.ApiKeys": presented keys by outcome (success, invalid, not_accepted). Never the key or its prefix.</summary>
public sealed class ApiKeyMetrics(IMeterFactory meters)
{
    public const string MeterName = "Pingra.ApiKeys";

    private readonly Counter<long> _authentications = meters.Create(MeterName).CreateCounter<long>(
        "pingra.api_keys.authentications", description: "Requests that presented an API key, by outcome.");

    public void Authenticated(string outcome) => _authentications.Add(1, new KeyValuePair<string, object?>("outcome", outcome));
}
