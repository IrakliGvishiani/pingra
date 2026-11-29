using Pingra.Application.Common;
using Pingra.Domain.Common;

namespace Pingra.Application.Organizations;

public sealed record InvitationPreviewDto(string OrganizationName, string Role, string Email, string Status);

/// <summary>
/// The invitation whose token was presented in this scope. The query filter lets the holder of a token see exactly
/// that invitation and nothing else, with or without a signed-in user.
/// </summary>
public interface IPresentedInvitation
{
    string? TokenHash { get; }

    void Present(string tokenHash);
}

public sealed class PresentedInvitation : IPresentedInvitation
{
    public string? TokenHash { get; private set; }

    public void Present(string tokenHash) => TokenHash = tokenHash;
}

public interface IInvitationPreviewReader
{
    /// <summary>The presented invitation, or null.</summary>
    Task<InvitationPreviewDto?> ReadAsync(DateTimeOffset now, CancellationToken ct);
}

/// <summary>Shows an invitee what they were invited to. Possession of the token is the authorization.</summary>
public sealed class PreviewInvitation(
    IPresentedInvitation presented, IInvitationPreviewReader reader, ITokenGenerator tokens, TimeProvider timeProvider)
{
    public async Task<InvitationPreviewDto> ExecuteAsync(string? token, CancellationToken ct)
    {
        if (!string.IsNullOrEmpty(token))
        {
            presented.Present(tokens.Hash(token));
            if (await reader.ReadAsync(timeProvider.GetUtcNow(), ct) is { } preview)
            {
                return preview;
            }
        }

        throw DomainException.NotFound(ErrorCodes.InvitationNotFound, "The invitation does not exist.");
    }
}
