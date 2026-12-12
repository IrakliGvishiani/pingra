import { HttpErrorResponse } from '@angular/common/http';
import { problem } from '../../../testing/fakes';
import { ApiError } from './api-error';
import { GENERIC_ERROR, GENERIC_FIELD_ERROR, errorMessage, fieldMessage } from './error-messages';

describe('ApiError', () => {
  const from = (status: number, error: unknown) => ApiError.from(new HttpErrorResponse({ status, error }));

  it('takes code, field codes and correlation id from a problem', () => {
    const error = from(400, {
      ...problem('validation_failed', {
        password: [
          { code: 'password_too_short', message: 'x' },
          { code: 'password_requires_digit', message: 'y' },
        ],
      }),
      correlationId: 'c-1',
    });
    expect(error.code).toBe('validation_failed');
    expect(error.fields).toEqual({ password: ['password_too_short', 'password_requires_digit'] });
    expect(error.correlationId).toBe('c-1');
  });

  for (const body of [null, 'text', '<html>', [], { code: 42, errors: 'x' }, { errors: { a: null, b: [null, 1, {}] } }]) {
    it(`survives the unexpected body ${JSON.stringify(body)}`, () => {
      const error = from(502, body);
      expect(error.code).toBe('unexpected_response');
      expect(errorMessage(error)).toBe(GENERIC_ERROR);
      expect(Object.values(error.fields).flat()).toEqual([]);
    });
  }

  it('is a network error without an answer', () => {
    expect(from(0, new ProgressEvent('error')).code).toBe('network_error');
    expect(ApiError.from(new TypeError('x')).code).toBe('network_error');
  });
});

describe('Error messages', () => {
  // Every code of the API (ErrorCodes.cs, ProblemCodes, IdentityPasswordPolicy) that a user can run into.
  const codes = [
    'validation_failed', 'forbidden', 'not_found', 'unauthorized', 'internal_error', 'invalid_credentials',
    'email_not_confirmed', 'invalid_refresh_token', 'invalid_token', 'wrong_current_password', 'slug_taken', 'last_owner',
    'member_not_found', 'already_member', 'invitation_not_found', 'invitation_already_pending', 'invitation_expired',
    'invitation_revoked', 'invitation_already_accepted', 'invalid_transfer',
    'monitor_not_found', 'plan_limit_reached', 'incident_not_found', 'channel_not_found', 'channel_disabled', 'channel_has_no_secret', 'test_too_soon', 'check_now_too_soon', 'monitor_paused', 'range_not_supported_yet',
    'organization_not_found',
  ];
  const fields = [
    'required', 'too_long', 'invalid_format', 'invalid_value', 'reserved', 'out_of_range', 'password_policy',
    'password_too_short', 'password_requires_upper', 'password_requires_lower', 'password_requires_digit',
    'password_requires_symbol',
    'scheme_not_allowed', 'credentials_not_allowed', 'interval_below_plan_minimum', 'exceeds_interval', 'too_many_items', 'too_many',
    'target_not_a_member', 'masked_target', 'webhook_scheme', 'webhook_credentials', 'invalid_name', 'forbidden_header', 'duplicate_name', 'secret_header_value_required', 'not_allowed_for_method', 'body_contains_not_allowed_for_head',
    'unknown_plan',
  ];

  for (const code of codes) {
    it(`has a text for ${code}`, () => expect(errorMessage(new ApiError(400, code))).not.toBe(GENERIC_ERROR));
  }

  for (const code of fields) {
    it(`has a text for the field code ${code}`, () => expect(fieldMessage(code)).not.toBe(GENERIC_FIELD_ERROR));
  }

  it('uses the agreed text for failed sign-ins', () =>
    expect(errorMessage(new ApiError(401, 'invalid_credentials'))).toBe(
      'Wrong credentials or the account is temporarily locked.',
    ));

  for (const code of ['brand_new_code', '', 'constructor', 'toString', '__proto__']) {
    it(`is generic for the unknown code "${code}"`, () => {
      expect(errorMessage(new ApiError(400, code))).toBe(GENERIC_ERROR);
      expect(fieldMessage(code)).toBe(GENERIC_FIELD_ERROR);
    });
  }
});
