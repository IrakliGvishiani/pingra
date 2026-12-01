namespace Pingra.Domain.Alerts;

public enum SendStatus
{
    Sent,

    /// <summary>It may work later.</summary>
    Failed,

    /// <summary>It was not sent and never will be.</summary>
    Refused,
}

/// <summary>
/// How an attempt ended. The reason is a code of our own, because it is stored and shown: no text of another server, no
/// address and no URL can get here.
/// </summary>
public sealed record SendResult
{
    public const int MaxReasonLength = 50;

    private SendResult(SendStatus status, string? reason)
    {
        Status = status;
        Reason = reason;
    }

    public static SendResult Sent { get; } = new(SendStatus.Sent, null);

    public SendStatus Status { get; }

    /// <summary>Null when it was sent.</summary>
    public string? Reason { get; }

    public static SendResult Failed(string reason) => new(SendStatus.Failed, Code(reason));

    public static SendResult Refused(string reason) => new(SendStatus.Refused, Code(reason));

    private static string Code(string reason) =>
        reason.Length is > 0 and <= MaxReasonLength && reason.All(c => c is '_' || char.IsAsciiLetterLower(c) || char.IsAsciiDigit(c))
            ? reason
            : throw new ArgumentException("A reason is a short code.", nameof(reason));
}

/// <summary>Why a message did not arrive.</summary>
public static class SendReasons
{
    public const string ChannelDisabled = "channel_disabled";
    public const string RecipientNotAMember = "recipient_not_a_member";
    public const string RedirectNotFollowed = "redirect_not_followed";
    public const string Timeout = "timeout";
    public const string EmailFailed = "email_failed";
    public const string Blocked = "blocked";
    public const string DnsFailed = "dns_failed";
    public const string TlsFailed = "tls_failed";
    public const string ConnectFailed = "connect_failed";
    public const string SecretUnreadable = "secret_unreadable";
    public const string InternalError = "internal_error";

    public static string Status(int statusCode) => $"status_{statusCode}";
}
