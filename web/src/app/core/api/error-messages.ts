import { ApiError } from './api-error';

/** The only place where codes of the API become text for people. */

export const GENERIC_ERROR = 'Something went wrong. Please try again.';
export const GENERIC_FIELD_ERROR = 'This value is not valid.';

const ERROR_MESSAGES: Readonly<Record<string, string>> = {
  network_error: 'Pingra cannot be reached. Check your connection and try again.',
  internal_error: 'Something went wrong on our side. Please try again.',
  service_unavailable: 'Pingra is temporarily unavailable. Please try again in a moment.',
  validation_failed: 'Please check the highlighted fields.',
  rate_limited: 'Too many requests. Please wait a moment and try again.',
  unauthorized: 'Your session has ended. Please sign in again.',
  forbidden: 'Your role does not allow this. It may have changed meanwhile.',
  not_found: 'This does not exist, or you are not a member.',

  invalid_credentials: 'Wrong credentials or the account is temporarily locked.',
  email_not_confirmed: 'Your email address is not confirmed yet.',
  invalid_refresh_token: 'Your session has ended. Please sign in again.',
  invalid_token: 'This link is invalid, has expired or was already used.',
  wrong_current_password: 'The current password is wrong, or the account is temporarily locked.',

  slug_taken: 'This address is already taken. Please choose another one.',
  last_owner: 'An organization must always have at least one Owner.',
  member_not_found: 'This person is no longer a member.',
  invalid_transfer: 'Ownership cannot be transferred to this person.',
  already_member: 'This person is already a member.',
  invitation_not_found:
    'This invitation was not found. It may belong to a different account: sign in with the address it was sent to.',
  invitation_already_pending: 'There is already a pending invitation for this address.',
  invitation_expired: 'This invitation has expired. Ask for a new one.',
  invitation_revoked: 'This invitation was revoked.',
  invitation_already_accepted: 'This invitation was already accepted.',

  monitor_not_found: 'This monitor does not exist any more.',
  plan_limit_reached: 'Your plan does not allow more monitors.',
  check_now_too_soon: 'Please wait ten seconds between two requested checks.',
  monitor_paused: 'This monitor is paused. Resume it to check it.',
  range_not_supported_yet: 'This period is not available yet.',
};

const FIELD_MESSAGES: Readonly<Record<string, string>> = {
  required: 'This field is required.',
  too_long: 'This is too long.',
  invalid_format: 'This does not have the right format.',
  invalid_value: 'This value is not allowed.',
  reserved: 'This name is reserved.',
  out_of_range: 'This value is out of range.',
  password_too_short: 'Use at least 10 characters.',
  password_requires_upper: 'Add an upper-case letter.',
  password_requires_lower: 'Add a lower-case letter.',
  password_requires_digit: 'Add a digit.',
  password_requires_symbol: 'Add a symbol.',
  password_policy: 'This password does not meet the rules.',
  mismatch: 'This does not match.',

  scheme_not_allowed: 'Use an HTTP or HTTPS address.',
  credentials_not_allowed: 'Remove the user name and password from the address. Use a secret header instead.',
  interval_below_plan_minimum: 'Your plan does not allow such a short interval.',
  exceeds_interval: 'The timeout must not be longer than the interval.',
  too_many_items: 'Use at most 10 codes or ranges.',
  too_many: 'These are too many.',
  invalid_name: 'This is not a valid header name.',
  forbidden_header: 'This header cannot be set.',
  duplicate_name: 'This name is used more than once.',
  secret_header_value_required: 'Enter the value of the secret header.',
  not_allowed_for_method: 'Only POST requests can have a body.',
  body_contains_not_allowed_for_head: 'Responses to HEAD have no body to search. Use GET or POST.',
};

/** Check errors that need an explanation, because they are not about the target and somebody has to act. */
const CHECK_NOTICES: Readonly<Record<string, string>> = {
  ConfigurationError: "Pingra could not read the monitor's secret settings. Re-enter the secret headers.",
};

export function errorMessage(error: ApiError): string {
  if (error.code === 'plan_limit_reached' && error.usage) {
    return `Your plan allows ${error.usage.limit} monitors and ${error.usage.usage} are in use. Delete one to make room.`;
  }
  return lookup(ERROR_MESSAGES, error.code) ?? GENERIC_ERROR;
}

export function fieldMessage(code: string): string {
  return lookup(FIELD_MESSAGES, code) ?? GENERIC_FIELD_ERROR;
}

export function checkNotice(errorType: string | null): string | null {
  return errorType === null ? null : (lookup(CHECK_NOTICES, errorType) ?? null);
}

function lookup(messages: Readonly<Record<string, string>>, code: string): string | undefined {
  return Object.hasOwn(messages, code) ? messages[code] : undefined;
}
