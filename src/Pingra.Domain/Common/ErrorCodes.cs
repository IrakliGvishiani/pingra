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

    public const string MonitorNotFound = "monitor_not_found";
    public const string MonitorPaused = "monitor_paused";
    public const string ChannelNotFound = "channel_not_found";
    public const string ChannelHasNoSecret = "channel_has_no_secret";
    public const string ChannelDisabled = "channel_disabled";
    public const string TestTooSoon = "test_too_soon";
    public const string IncidentNotFound = "incident_not_found";
    public const string TargetNotAMember = "target_not_a_member";
    public const string CheckNowTooSoon = "check_now_too_soon";
    public const string RangeNotSupportedYet = "range_not_supported_yet";
    public const string PlanLimitReached = "plan_limit_reached";
    public const string OrganizationNotFound = "organization_not_found"; // platform admin only; members get not_found
    public const string UnknownPlan = "unknown_plan";
    public const string StatusPageNotFound = "status_page_not_found";
    public const string StatusPageEmpty = "status_page_empty";
    public const string ApiKeyNotFound = "api_key_not_found";
    public const string InvalidApiKey = "invalid_api_key";
    public const string ApiKeyNotAccepted = "api_key_not_accepted";
    public const string InsufficientScope = "insufficient_scope";

    // Field-level codes
    public const string Required = "required";
    public const string TooLong = "too_long";
    public const string InvalidFormat = "invalid_format";
    public const string InvalidValue = "invalid_value";
    public const string Reserved = "reserved";
    public const string OutOfRange = "out_of_range";
    public const string PasswordPolicy = "password_policy";

    // Field-level codes of monitors
    public const string SchemeNotAllowed = "scheme_not_allowed";
    public const string CredentialsNotAllowed = "credentials_not_allowed";
    public const string IntervalBelowPlanMinimum = "interval_below_plan_minimum";
    public const string ExceedsInterval = "exceeds_interval";
    public const string TooManyItems = "too_many_items";
    public const string TooMany = "too_many";
    public const string InvalidName = "invalid_name";
    public const string ForbiddenHeader = "forbidden_header";
    public const string DuplicateName = "duplicate_name";
    public const string SecretHeaderValueRequired = "secret_header_value_required";
    public const string NotAllowedForMethod = "not_allowed_for_method";
    public const string BodyContainsNotAllowedForHead = "body_contains_not_allowed_for_head";
    public const string NotSupportedByMonitors = "not_supported_by_monitors";

    // The request runner
    public const string RateLimited = "rate_limited";
    public const string RequestRunNotFound = "request_run_not_found";
    public const string SourceRequired = "source_required";
}
