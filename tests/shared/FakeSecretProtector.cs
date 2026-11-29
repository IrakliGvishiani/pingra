using System.Text;
using Pingra.Application.Security;
using Pingra.Domain.Monitors;

namespace Pingra.Integration.Tests.Fixtures;

/// <summary>Not encryption: base64 with a counter. Linked into the test projects, checked by SecretProtectorContract.</summary>
public sealed class FakeSecretProtector : ISecretProtector
{
    private const string Prefix = "fake:";
    private int _counter;

    public ProtectedValue Protect(string plainText) =>
        new($"{Prefix}{++_counter}:{Convert.ToBase64String(Encoding.UTF8.GetBytes(plainText))}");

    public string Unprotect(ProtectedValue value)
    {
        var parts = value.Ciphertext.Split(':');
        try
        {
            return parts.Length == 3 && value.Ciphertext.StartsWith(Prefix, StringComparison.Ordinal)
                ? Encoding.UTF8.GetString(Convert.FromBase64String(parts[2]))
                : throw new SecretUnreadableException();
        }
        catch (FormatException)
        {
            throw new SecretUnreadableException();
        }
    }
}
