namespace Pingra.Domain.Alerts;

public enum SendStatus
{
    Sent,

    /// <summary>It may work later.</summary>
    Failed,

    /// <summary>It was attempted, and another attempt would have the same result.</summary>
    Rejected,

    /// <summary>It was not attempted and never will be.</summary>
    Refused,
}

/// <summary>
/// How an attempt ended. The reason is a code of our own, because it is stored and shown: no text of another server, no
/// address and no URL can get here.
/// </summary>
public sealed record SendResult
{
    public const int MaxReasonLength = 50;

    /// <summary>The longest pause that the other side may ask for.</summary>
    public static readonly TimeSpan MaxRetryAfter = TimeSpan.FromHours(1);

    private SendResult(SendStatus status, string? reason, TimeSpan? retryAfter = null)
    {
        RetryAfter = retryAfter;
        Status = status;
        Reason = reason;
    }

    public static SendResult Sent { get; } = new(SendStatus.Sent, null);

    public SendStatus Status { get; }

    /// <summary>Null when it was sent.</summary>
    public string? Reason { get; }

    /// <summary>What the other side asked for, within limits. Null when it did not.</summary>
    public TimeSpan? RetryAfter { get; }

    public static SendResult Failed(string reason, TimeSpan? retryAfter = null) =>
        new(SendStatus.Failed, Code(reason), retryAfter > MaxRetryAfter ? MaxRetryAfter : retryAfter > TimeSpan.Zero ? retryAfter : null);

    public static SendResult Rejected(string reason) => new(SendStatus.Rejected, Code(reason));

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
    public const string ChannelDeleted = "channel_deleted";
    public const string RecipientNotAMember = "recipient_not_a_member";
    public const string RedirectNotFollowed = "redirect_not_followed";
    public const string Timeout = "timeout";
    public const string EmailFailed = "email_failed";
    public const string Blocked = "blocked";
    public const string DnsFailed = "dns_failed";
    public const string TlsFailed = "tls_failed";
    public const string ConnectFailed = "connect_failed";
    public const string SecretUnreadable = "secret_unreadable";
    public const string UrlInvalid = "url_invalid";

    /// <summary>The worker died during the attempt. Also written by the claim, which finds the lease that it left.</summary>
    public const string Interrupted = "interrupted";
    public const string InternalError = "internal_error";

    public static string Status(int statusCode) => $"status_{statusCode}";
}
