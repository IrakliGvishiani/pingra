using Microsoft.AspNetCore.Identity;
using Pingra.Domain.Common;

namespace Pingra.Infrastructure.Identity;

/// <summary>Makes Identity use the normalization of the domain. User name and email are the same value.</summary>
public sealed class EmailLookupNormalizer : ILookupNormalizer
{
    public string? NormalizeEmail(string? email) => email is null ? null : EmailAddress.Normalize(email);

    public string? NormalizeName(string? name) => NormalizeEmail(name);
}
