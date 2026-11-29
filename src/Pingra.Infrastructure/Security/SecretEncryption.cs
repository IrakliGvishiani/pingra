using System.ComponentModel.DataAnnotations;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using Microsoft.Extensions.Options;
using Pingra.Application.Security;
using Pingra.Domain.Monitors;

namespace Pingra.Infrastructure.Security;

/// <summary>
/// Keys for stored secrets, bound from "Secrets:Encryption". New values are encrypted with the active key; the other
/// keys stay so that older values can still be read (ADR 0010).
/// </summary>
public sealed partial class SecretEncryptionOptions : IValidatableObject
{
    public const string SectionName = "Secrets:Encryption";
    public const int KeyBytes = 32;

    [Required]
    public string ActiveKeyId { get; set; } = string.Empty;

    /// <summary>Key id to base64 of 32 random bytes.</summary>
    public Dictionary<string, string> Keys { get; set; } = [];

    public IEnumerable<ValidationResult> Validate(ValidationContext validationContext)
    {
        // Ids only: a key must never reach a message.
        foreach (var (id, key) in Keys)
        {
            if (!KeyId().IsMatch(id))
            {
                yield return new ValidationResult("Secrets:Encryption:Keys: a key id has 1 to 32 letters, digits, '-' or '_'.");
            }
            else if (!TryDecode(key, out _))
            {
                yield return new ValidationResult($"Secrets:Encryption:Keys:{id} must be the base64 form of {KeyBytes} bytes.");
            }
        }

        if (!Keys.ContainsKey(ActiveKeyId))
        {
            yield return new ValidationResult("Secrets:Encryption:ActiveKeyId must name one of the keys.");
        }
    }

    public static bool TryDecode(string? text, out byte[] key)
    {
        var buffer = new byte[KeyBytes + 3];
        var valid = Convert.TryFromBase64String(text ?? string.Empty, buffer, out var written) && written == KeyBytes;
        key = valid ? buffer[..KeyBytes] : [];
        return valid;
    }

    [GeneratedRegex("^[A-Za-z0-9_-]{1,32}\\z")]
    private static partial Regex KeyId();
}

/// <summary>AES-256-GCM. Format: v1:{key id}:{base64 of nonce, ciphertext and tag}.</summary>
internal sealed class AesGcmSecretProtector : ISecretProtector
{
    private const string Version = "v1";
    private const int NonceBytes = 12;
    private const int TagBytes = 16;

    private readonly string _activeKeyId;
    private readonly Dictionary<string, byte[]> _keys;

    public AesGcmSecretProtector(IOptions<SecretEncryptionOptions> options)
    {
        _activeKeyId = options.Value.ActiveKeyId;
        _keys = options.Value.Keys.ToDictionary(
            pair => pair.Key,
            pair => SecretEncryptionOptions.TryDecode(pair.Value, out var key)
                ? key
                : throw new InvalidOperationException($"The encryption key {pair.Key} is invalid."),
            StringComparer.Ordinal);
    }

    public ProtectedValue Protect(string plainText)
    {
        var plain = Encoding.UTF8.GetBytes(plainText);
        var blob = new byte[NonceBytes + plain.Length + TagBytes];
        var nonce = blob.AsSpan(0, NonceBytes);
        RandomNumberGenerator.Fill(nonce);

        using var aes = new AesGcm(_keys[_activeKeyId], TagBytes);
        aes.Encrypt(nonce, plain, blob.AsSpan(NonceBytes, plain.Length), blob.AsSpan(NonceBytes + plain.Length), Header(_activeKeyId));
        CryptographicOperations.ZeroMemory(plain);
        return new ProtectedValue($"{Version}:{_activeKeyId}:{Convert.ToBase64String(blob)}");
    }

    public string Unprotect(ProtectedValue value)
    {
        var parts = value.Ciphertext.Split(':');
        if (parts.Length != 3 || parts[0] != Version || !_keys.TryGetValue(parts[1], out var key))
        {
            throw new SecretUnreadableException();
        }

        try
        {
            var blob = Convert.FromBase64String(parts[2]);
            if (blob.Length < NonceBytes + TagBytes)
            {
                throw new SecretUnreadableException();
            }

            var plain = new byte[blob.Length - NonceBytes - TagBytes];
            using var aes = new AesGcm(key, TagBytes);
            aes.Decrypt(
                blob.AsSpan(0, NonceBytes),
                blob.AsSpan(NonceBytes, plain.Length),
                blob.AsSpan(NonceBytes + plain.Length),
                plain,
                Header(parts[1]));
            return Encoding.UTF8.GetString(plain);
        }
        catch (Exception ex) when (ex is FormatException or CryptographicException)
        {
            // The cause is dropped on purpose: nothing about the value should reach a log.
            throw new SecretUnreadableException();
        }
    }

    /// <summary>Authenticates version and key id along with the ciphertext.</summary>
    private static byte[] Header(string keyId) => Encoding.UTF8.GetBytes($"{Version}:{keyId}");
}
