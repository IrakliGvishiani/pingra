using Pingra.Domain.Common;

namespace Pingra.Application.Auth;

public interface IProfileWriter
{
    /// <summary>The updated account, or null when the user does not exist.</summary>
    Task<UserAccount?> SetDisplayNameAsync(Guid userId, string displayName, CancellationToken cancellationToken);
}

public sealed class UpdateProfile(IProfileWriter profiles)
{
    public async Task<UserAccount> ExecuteAsync(Guid userId, string? displayName, CancellationToken ct)
    {
        var errors = new List<FieldError>();
        var name = FieldRules.Text(displayName, "displayName", UserAccount.DisplayNameMaxLength, errors);
        FieldRules.ThrowIfAny(errors);

        return await profiles.SetDisplayNameAsync(userId, name, ct)
            ?? throw DomainException.NotFound(ErrorCodes.NotFound, "Not found.");
    }
}
