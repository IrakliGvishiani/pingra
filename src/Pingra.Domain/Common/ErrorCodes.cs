namespace Pingra.Domain.Common;

/// <summary>Stable error codes of the API contract. Never rename or reuse a value.</summary>
public static class ErrorCodes
{
    public const string ValidationFailed = "validation_failed";
    public const string Forbidden = "forbidden";
    public const string NotFound = "not_found";

    public const string InvalidCredentials = "invalid_credentials";
    public const string EmailNotConfirmed = "email_not_confirmed";
    public const string InvalidRefreshToken = "invalid_refresh_token";
    public const string InvalidToken = "invalid_token";
    public const string WrongCurrentPassword = "wrong_current_password";
    public const string ClientHeaderRequired = "client_header_required";

    public const string SlugTaken = "slug_taken";
    public const string LastOwner = "last_owner";
    public const string MemberNotFound = "member_not_found";
    public const string AlreadyMember = "already_member";
    public const string InvitationNotFound = "invitation_not_found";
    public const string InvitationPending = "invitation_already_pending";
    public const string InvitationExpired = "invitation_expired";
    public const string InvitationRevoked = "invitation_revoked";
    public const string InvitationAccepted = "invitation_already_accepted";
    public const string InvalidTransfer = "invalid_transfer";

    // Field-level codes
    public const string Required = "required";
    public const string TooLong = "too_long";
    public const string InvalidFormat = "invalid_format";
    public const string InvalidValue = "invalid_value";
    public const string Reserved = "reserved";
    public const string OutOfRange = "out_of_range";
    public const string PasswordPolicy = "password_policy";
}
