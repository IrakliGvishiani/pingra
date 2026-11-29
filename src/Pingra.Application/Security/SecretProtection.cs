using Pingra.Domain.Monitors;

namespace Pingra.Application.Security;

/// <summary>Encrypts secrets before they are stored. Implementations never put plain text or keys into messages.</summary>
public interface ISecretProtector
{
    /// <summary>Two calls with the same text give different results.</summary>
    ProtectedValue Protect(string plainText);

    /// <exception cref="SecretUnreadableException">The value was changed, or its key is not available.</exception>
    string Unprotect(ProtectedValue value);
}

public sealed class SecretUnreadableException()
    : Exception("A stored secret cannot be read. It was changed, or the key it was encrypted with is missing.");
