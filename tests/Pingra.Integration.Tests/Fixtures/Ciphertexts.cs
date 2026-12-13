using System.Text.RegularExpressions;

namespace Pingra.Integration.Tests.Fixtures;

/// <summary>
/// Stored rows hold protected values ("v1:&lt;key id&gt;:&lt;base64&gt;", SecretEncryption) whose bytes are random. "The secret is not in
/// the row" must not be checked against those bytes: a short string turns up in random base64 now and then (the old "T0" check
/// failed in about one run in twenty). Instead, the protected values are taken out and counted, the rest of the row must not
/// contain the plain value, and each protected value is checked by decrypting it.
/// </summary>
public static partial class Ciphertexts
{
    public const string Placeholder = "<protected>";

    /// <summary>The text with every protected value replaced by <see cref="Placeholder"/>, and the values that were replaced.</summary>
    public static (string Remainder, IReadOnlyList<string> Protected) TakeOut(string text)
    {
        var found = new List<string>();
        var rest = Protected().Replace(text, m =>
        {
            found.Add(m.Value);
            return Placeholder;
        });
        return (rest, found);
    }

    // The same key id rule as SecretEncryption; base64 with its padding.
    [GeneratedRegex("v1:[A-Za-z0-9_-]{1,32}:[A-Za-z0-9+/]+={0,2}")]
    private static partial Regex Protected();
}
