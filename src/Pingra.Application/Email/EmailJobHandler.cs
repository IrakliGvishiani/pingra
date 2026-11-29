using Pingra.Application.Auth;
using Pingra.Application.Common;
using Pingra.Domain.Auth;

namespace Pingra.Application.Email;

/// <summary>Turns a queued job into a message and sends it. Runs in its own scope, after the response.</summary>
public sealed class EmailJobHandler(
    IAccountReader accounts,
    IAccountLock accountLock,
    IOneTimeTokenStore oneTimeTokens,
    ITokenGenerator tokens,
    IUnitOfWork unitOfWork,
    IEmailSender sender,
    EmailTemplates templates,
    TimeProvider timeProvider)
{
    public async Task HandleAsync(EmailJob job, CancellationToken ct)
    {
        var message = job switch
        {
            EmailJob.Confirmation confirmation => await ConfirmationAsync(confirmation, ct),
            EmailJob.PasswordReset reset => await PasswordResetAsync(reset, ct),
            EmailJob.Invitation invitation =>
                templates.Invite(invitation.Email, invitation.OrganizationName, invitation.Role, invitation.Token),
            _ => throw new ArgumentOutOfRangeException(nameof(job)),
        };

        if (message is not null)
        {
            await sender.SendAsync(message, ct);
        }
    }

    private async Task<EmailMessage?> ConfirmationAsync(EmailJob.Confirmation job, CancellationToken ct)
    {
        var user = await accounts.FindByEmailAsync(job.Email, ct);
        if (user is null)
        {
            return null;
        }

        if (user.EmailConfirmed)
        {
            return job.NotifyIfConfirmed ? templates.AlreadyRegistered(user.Email, user.DisplayName) : null;
        }

        var token = await IssueAsync(user.Id, OneTimeTokenPurpose.ConfirmEmail, ct);
        return templates.Confirm(user.Email, user.DisplayName, token);
    }

    private async Task<EmailMessage?> PasswordResetAsync(EmailJob.PasswordReset job, CancellationToken ct)
    {
        var user = await accounts.FindByEmailAsync(job.Email, ct);
        if (user is null)
        {
            return null;
        }

        var token = await IssueAsync(user.Id, OneTimeTokenPurpose.ResetPassword, ct);
        return templates.ResetPassword(user.Email, user.DisplayName, token);
    }

    /// <summary>Only the newest link of each kind is valid.</summary>
    private Task<string> IssueAsync(Guid userId, OneTimeTokenPurpose purpose, CancellationToken ct) => unitOfWork.InTransactionAsync(
        async () =>
        {
            await accountLock.LockAsync(userId, ct);
            await oneTimeTokens.DeleteAllAsync(userId, purpose, ct);
            var raw = tokens.Create();
            oneTimeTokens.Add(OneTimeToken.Create(userId, purpose, tokens.Hash(raw), timeProvider.GetUtcNow()));
            return raw;
        },
        ct);
}
