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
};

export function errorMessage(error: ApiError): string {
  return lookup(ERROR_MESSAGES, error.code) ?? GENERIC_ERROR;
}

export function fieldMessage(code: string): string {
  return lookup(FIELD_MESSAGES, code) ?? GENERIC_FIELD_ERROR;
}

function lookup(messages: Readonly<Record<string, string>>, code: string): string | undefined {
  return Object.hasOwn(messages, code) ? messages[code] : undefined;
}
