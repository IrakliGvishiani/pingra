using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace Pingra.DemoTarget;

/// <summary>Bound from "Sink". Without a secret every signature counts as invalid.</summary>
public sealed class SinkOptions
{
    public const string SectionName = "Sink";

    public string? Secret { get; set; }
}

/// <summary>A received webhook. Body is the JSON as it arrived.</summary>
public sealed record SinkDelivery(
    DateTimeOffset ReceivedAt,
    string? DeliveryId,
    string? Event,
    bool SignatureValid,
    string? SignatureProblem,
    int AnsweredWith,
    JsonElement? Body);

/// <summary>
/// Receives webhooks for the demo, like a real receiver would (docs/webhooks.md). Keeps the newest ones in memory and can
/// be told to fail. Thread-safe.
/// </summary>
public sealed class WebhookSink(TimeProvider time)
{
    public const int Capacity = 50;
    public const int MaxBodyBytes = 64 * 1024;
    public const int MaxFailures = 1000;

    private static readonly TimeSpan _tolerance = TimeSpan.FromMinutes(5);

    private readonly Lock _lock = new();
    private readonly Queue<SinkDelivery> _deliveries = new();
    private int _failures;

    public int RemainingFailures
    {
        get
        {
            lock (_lock)
            {
                return _failures;
            }
        }
    }

    /// <summary>The newest first.</summary>
    public IReadOnlyList<SinkDelivery> Deliveries
    {
        get
        {
            lock (_lock)
            {
                return [.. _deliveries.Reverse()];
            }
        }
    }

    public void FailNext(int count)
    {
        lock (_lock)
        {
            _failures = count;
        }
    }

    /// <summary>The status to answer with: 500 while it was told to fail, 401 for a wrong signature, otherwise 204.</summary>
    public int Receive(string? deliveryId, string? alertEvent, string? signature, byte[] body, string? secret)
    {
        var problem = FindProblem(secret, signature, body, time.GetUtcNow());
        lock (_lock)
        {
            var failing = _failures > 0;
            _failures = failing ? _failures - 1 : 0;
            var status = failing ? 500 : problem is null ? 204 : 401;
            _deliveries.Enqueue(new SinkDelivery(time.GetUtcNow(), deliveryId, alertEvent, problem is null, problem, status, Parse(body)));
            if (_deliveries.Count > Capacity)
            {
                _deliveries.Dequeue();
            }

            return status;
        }
    }

    /// <summary>Null when the signature is right.</summary>
    public static string? FindProblem(string? secret, string? signature, byte[] body, DateTimeOffset now)
    {
        if (string.IsNullOrEmpty(secret))
        {
            return "no_secret_configured";
        }

        var parts = (signature ?? string.Empty).Split(',').Select(p => p.Split('=', 2)).Where(p => p.Length == 2).ToList();
        var time = parts.FirstOrDefault(p => p[0] == "t")?[1];
        var mac = parts.FirstOrDefault(p => p[0] == "v1")?[1];
        if (mac is null || !long.TryParse(time, NumberStyles.None, CultureInfo.InvariantCulture, out var seconds))
        {
            return "malformed";
        }

        if (Math.Abs(now.ToUnixTimeSeconds() - seconds) > (long)_tolerance.TotalSeconds)
        {
            return "too_old_or_too_new";
        }

        byte[] signed = [.. Encoding.UTF8.GetBytes($"{time}."), .. body];
        var expected = Convert.ToHexStringLower(HMACSHA256.HashData(Encoding.UTF8.GetBytes(secret), signed));
        return CryptographicOperations.FixedTimeEquals(Encoding.UTF8.GetBytes(expected), Encoding.UTF8.GetBytes(mac)) ? null : "wrong";
    }

    private static JsonElement? Parse(byte[] body)
    {
        try
        {
            using var document = JsonDocument.Parse(body);
            return document.RootElement.Clone();
        }
        catch (JsonException)
        {
            return null;
        }
    }
}
