using System.Net;

namespace Pingra.Application.Email;

/// <summary>
/// Simple text and HTML bodies. Tokens are placed in the URL fragment, which browsers never send to a server,
/// so they do not end up in access logs or Referer headers. All inserted values are HTML-encoded.
/// </summary>
public sealed class EmailTemplates(WebOptions web)
{
    public EmailMessage Confirm(string to, string displayName, string token) => Build(
        to,
        "Confirm your Pingra email address",
        $"Hello {displayName},",
        "please confirm your email address to activate your Pingra account. The link is valid for 24 hours.",
        "Confirm email",
        Link("/auth/confirm-email", token),
        "If you did not create an account, ignore this email.");

    public EmailMessage AlreadyRegistered(string to, string displayName) => Build(
        to,
        "You already have a Pingra account",
        $"Hello {displayName},",
        "someone tried to register with this address, but you already have an account. Sign in, or reset your password if you forgot it.",
        "Sign in",
        Link("/auth/login", null),
        "If this was not you, no action is needed.");

    public EmailMessage ResetPassword(string to, string displayName, string token) => Build(
        to,
        "Reset your Pingra password",
        $"Hello {displayName},",
        "use this link to choose a new password. It is valid for one hour and signs you out on all devices.",
        "Reset password",
        Link("/auth/reset-password", token),
        "If you did not ask for this, ignore this email. Your password stays unchanged.");

    public EmailMessage Invite(string to, string organizationName, string role, string token) => Build(
        to,
        "You are invited to an organization on Pingra",
        "Hello,",
        $"you are invited to join {organizationName} as {role}. Sign in with this email address to accept. The invitation is valid for 7 days.",
        "View invitation",
        Link("/invitations/accept", token),
        "If you do not know the sender, ignore this email.");

    private string Link(string path, string? token) =>
        web.BaseUrl.TrimEnd('/') + path + (token is null ? string.Empty : "#token=" + Uri.EscapeDataString(token));

    private static EmailMessage Build(
        string to, string subject, string greeting, string text, string action, string link, string footer)
    {
        static string E(string value) => WebUtility.HtmlEncode(value);

        var textBody = $"{greeting}\n\n{text}\n\n{action}: {link}\n\n{footer}\n";
        var htmlBody = $"""
            <!doctype html>
            <html lang="en"><body style="font-family:sans-serif;max-width:36rem">
            <p>{E(greeting)}</p>
            <p>{E(text)}</p>
            <p><a href="{E(link)}">{E(action)}</a></p>
            <p style="color:#5d6673">{E(footer)}</p>
            </body></html>
            """;
        return new EmailMessage(to, subject, textBody, htmlBody);
    }
}
