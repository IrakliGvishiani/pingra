// The example of docs/webhooks.md. A test compares the two.
// begin
using System.Globalization;
using System.Security.Cryptography;
using System.Text;

public static class PingraWebhook
{
    public static bool IsValid(string secret, string signatureHeader, byte[] rawBody, DateTimeOffset now)
    {
        var parts = signatureHeader.Split(',').Select(p => p.Split('=', 2)).Where(p => p.Length == 2).ToArray();
        var time = parts.FirstOrDefault(p => p[0] == "t")?[1];
        var signature = parts.FirstOrDefault(p => p[0] == "v1")?[1];
        if (signature is null || !long.TryParse(time, NumberStyles.None, CultureInfo.InvariantCulture, out var seconds))
        {
            return false;
        }

        // Replay protection: an old message is refused, even if its signature is right.
        if (Math.Abs(now.ToUnixTimeSeconds() - seconds) > 300)
        {
            return false;
        }

        byte[] signed = [.. Encoding.UTF8.GetBytes($"{time}."), .. rawBody];
        var expected = Convert.ToHexStringLower(HMACSHA256.HashData(Encoding.UTF8.GetBytes(secret), signed));
        return CryptographicOperations.FixedTimeEquals(Encoding.UTF8.GetBytes(expected), Encoding.UTF8.GetBytes(signature));
    }
}
// end
