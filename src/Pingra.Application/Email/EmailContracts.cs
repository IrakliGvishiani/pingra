using Pingra.Domain.Common;

namespace Pingra.Application.Email;

public sealed record EmailMessage(string To, string Subject, string TextBody, string HtmlBody);

/// <summary>Delivers one message. Throws when delivery fails.</summary>
public interface IEmailSender
{
    Task SendAsync(EmailMessage message, CancellationToken cancellationToken);
}

/// <summary>
/// Work done after the response was sent. Account lookups happen there too, so neither the answer nor its
/// timing tells whether an address is registered.
/// </summary>
public abstract record EmailJob
{
    /// <summary>Someone registered or asked to resend: confirm, remind, or (for unknown addresses) do nothing.</summary>
    public sealed record Confirmation(EmailAddress Email, bool NotifyIfConfirmed) : EmailJob;

    public sealed record PasswordReset(EmailAddress Email) : EmailJob;

    public sealed record Invitation(string Email, string OrganizationName, string Role, string Token) : EmailJob
    {
        // The generated ToString would print the token.
        public override string ToString() => nameof(Invitation);
    }
}

public interface IEmailQueue
{
    void Enqueue(EmailJob job);
}

/// <summary>Links in emails point to the web client, bound from the "Web" section.</summary>
public sealed class WebOptions
{
    public const string SectionName = "Web";

    public string BaseUrl { get; set; } = "http://localhost:4200";
}
