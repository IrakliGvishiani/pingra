import { ApiError } from './api-error';
import { DeliveryStatus } from './models';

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
  incident_not_found: 'This incident does not exist any more.',
  channel_not_found: 'This channel does not exist any more.',
  channel_disabled: 'This channel is disabled. Enable it to send a test.',
  channel_has_no_secret: 'Only webhook channels have a signing secret.',
  test_too_soon: 'Please wait ten seconds between two tests of a channel.',
  plan_limit_reached: 'Your plan does not allow more.',
  organization_not_found: 'This organization does not exist (anymore).',
  check_now_too_soon: 'Please wait ten seconds between two requested checks.',
  monitor_paused: 'This monitor is paused. Resume it to check it.',
  status_page_not_found: 'This status page does not exist any more.',
  status_page_empty: 'A status page needs at least one monitor to be published.',
  range_not_supported_yet: 'This period is not available yet.',
  request_run_not_found: 'This run is not in the history any more.',
  source_required: 'Choose a run of the history or a request to convert.',
};

const FIELD_MESSAGES: Readonly<Record<string, string>> = {
  required: 'This field is required.',
  too_long: 'This is too long.',
  invalid_format: 'This does not have the right format.',
  invalid_value: 'This value is not allowed.',
  reserved: 'This name is reserved.',
  out_of_range: 'This value is out of range.',
  unknown_plan: 'There is no such plan.',
  password_too_short: 'Use at least 10 characters.',
  password_requires_upper: 'Add an upper-case letter.',
  password_requires_lower: 'Add a lower-case letter.',
  password_requires_digit: 'Add a digit.',
  password_requires_symbol: 'Add a symbol.',
  password_policy: 'This password does not meet the rules.',
  mismatch: 'This does not match.',

  scheme_not_allowed: 'This scheme is not allowed. Webhooks need HTTPS, monitors HTTP or HTTPS.',
  target_not_a_member: 'Only confirmed members of this organization can receive alerts.',
  masked_target: 'Enter the complete URL, or leave this empty to keep the stored one.',
  webhook_scheme: 'Use an HTTPS address.',
  webhook_credentials: 'Remove the user name and password from the address.',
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
  not_supported_by_monitors: 'Monitors use GET, HEAD or POST.',
};

/** Check errors that need an explanation, because they are not about the target and somebody has to act. */
const CHECK_NOTICES: Readonly<Record<string, string>> = {
  ConfigurationError: "Pingra could not read the monitor's secret settings. Re-enter the secret headers.",
};

/** Why a monitor is down. */
const CAUSES: Readonly<Record<string, string>> = {
  Timeout: 'No complete answer in time',
  Dns: 'The host name could not be resolved',
  Connect: 'The connection failed',
  Tls: 'The secure connection failed',
  UnexpectedStatus: 'Unexpected status code',
  TooSlow: 'The answer was too slow',
  BodyMismatch: 'The response did not contain the expected text',
  Blocked: 'The target address is not allowed',
  TooManyRedirects: 'Too many redirects',
};

const RESOLVED: Readonly<Record<string, string>> = {
  Recovered: 'the monitor recovered',
  MonitorPaused: 'the monitor was paused',
};

/** Why a message did not arrive (SendReasons of the API). */
const DELIVERY_REASONS: Readonly<Record<string, string>> = {
  channel_disabled: 'the channel was disabled',
  channel_deleted: 'the channel was deleted',
  recipient_not_a_member: 'the recipient is not a confirmed member any more',
  redirect_not_followed: 'the receiver answered with a redirect, which is never followed',
  timeout: 'the receiver did not answer in time',
  email_failed: 'the mail server did not accept the message',
  blocked: 'the address or port of the target is not allowed',
  url_invalid: 'the stored target is not a valid URL',
  dns_failed: 'the host name of the receiver could not be resolved',
  tls_failed: 'the secure connection to the receiver failed',
  connect_failed: 'the receiver could not be reached',
  secret_unreadable: 'Pingra could not read the settings of the channel. Edit the channel and enter its target again',
  interrupted: 'Pingra was interrupted while sending',
  internal_error: 'something went wrong on our side',
};

const UNKNOWN_REASON = 'the reason is unknown';

function deliveryReason(code: string | null): string {
  const status = /^status_(\d{3})$/.exec(code ?? '');
  return status ? `the receiver answered with status ${status[1]}` : (lookup(DELIVERY_REASONS, code ?? '') ?? UNKNOWN_REASON);
}

export interface DeliveryState {
  readonly status: DeliveryStatus;
  readonly attempts: number;
  readonly lastError: string | null;
}

/** What happened to a message, in words, for every status of the outbox. */
export function deliveryText({ status, attempts, lastError }: DeliveryState): string {
  switch (status) {
    case 'Sent':
      return attempts > 1 ? `Delivered after ${attempts} attempts.` : 'Delivered.';
    case 'Pending':
      return attempts > 0 ? `Not delivered yet: ${deliveryReason(lastError)}. It is tried again.` : 'Waiting to be sent.';
    case 'Failed':
      return `Not delivered yet: ${deliveryReason(lastError)}. It is tried again.`;
    case 'Dead':
      return `Not delivered, and not tried again: ${deliveryReason(lastError)}.`;
    default:
      return 'The state of this message is unknown.';
  }
}

export function causeText(cause: string): string {
  return lookup(CAUSES, cause) ?? cause;
}

export function resolvedText(reason: string): string {
  return lookup(RESOLVED, reason) ?? reason;
}

export function errorMessage(error: ApiError): string {
  if (error.code === 'plan_limit_reached' && error.usage) {
    return `Your plan allows ${error.usage.limit} and ${error.usage.usage} are in use. Delete one to make room.`;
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
