using System.Globalization;
using System.Security.Cryptography;
using System.Text;

namespace Pingra.Application.Alerts;

/// <summary>
/// The value of X-Pingra-Signature (docs/webhooks.md). The time is part of what is signed, so that a receiver can refuse
/// old messages that somebody sends again.
/// </summary>
public static class WebhookSignature
{
    public static string Create(string secret, long unixSeconds, ReadOnlySpan<byte> body)
    {
        var time = unixSeconds.ToString(CultureInfo.InvariantCulture);
        using var hmac = IncrementalHash.CreateHMAC(HashAlgorithmName.SHA256, Encoding.UTF8.GetBytes(secret));
        hmac.AppendData(Encoding.UTF8.GetBytes($"{time}."));
        hmac.AppendData(body);
        return $"t={time},v1={Convert.ToHexStringLower(hmac.GetHashAndReset())}";
    }
}
