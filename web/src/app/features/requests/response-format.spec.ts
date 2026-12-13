import { fieldMessage } from '../../core/api/error-messages';
import { fieldLabel, formatSize, prettyBody, requestFieldMessage, runErrorText } from './response-format';

describe('Showing a response', () => {
  it('pretty-prints JSON', () => {
    expect(prettyBody('{"a":[1,2],"b":{"c":"x"}}', 'application/json; charset=utf-8')).toEqual({
      text: '{\n  "a": [\n    1,\n    2\n  ],\n  "b": {\n    "c": "x"\n  }\n}',
      json: true,
    });
    expect(prettyBody('{"a":1}', 'application/problem+json').json).toBe(true);
  });

  it('shows JSON that cannot be read, and every other type, as it came', () => {
    expect(prettyBody('{"a":', 'application/json')).toEqual({ text: '{"a":', json: false });
    expect(prettyBody('{"a":1}', 'text/plain')).toEqual({ text: '{"a":1}', json: false });
    expect(prettyBody('<b>x</b>', null)).toEqual({ text: '<b>x</b>', json: false });
  });

  it('formats sizes', () => {
    expect(formatSize(0)).toBe('0 B');
    expect(formatSize(1023)).toBe('1023 B');
    expect(formatSize(1536)).toBe('1.5 KB');
    expect(formatSize(1048576)).toBe('1 MB');
  });

  it('explains every stable error code of a run, and something for an unknown one', () => {
    for (const code of ['blocked_address', 'blocked_port', 'dns_failed', 'connection_refused', 'connection_failed', 'tls_error', 'timeout',
      'too_many_redirects', 'redirect_blocked', 'response_too_large', 'decompression_failed']) {
      expect(runErrorText(code)).not.toBe(runErrorText('something_new'));
    }
    expect(runErrorText('something_new')).toBe('The request got no answer.');
  });

  it('says what the request runner accepts when the scheme is not allowed, not what webhooks and monitors need', () => {
    expect(requestFieldMessage('scheme_not_allowed')).toBe(
      'The request runner sends only http and https requests. Use an http or https URL.',
    );
    expect(requestFieldMessage('scheme_not_allowed')).not.toContain('Webhooks');
  });

  it('uses the shared texts for every other field code', () => {
    for (const code of ['required', 'too_long', 'forbidden_header', 'duplicate_name', 'not_allowed_for_method', 'something_new']) {
      expect(requestFieldMessage(code)).toBe(fieldMessage(code));
    }
  });

  it('names the fields of the request', () => {
    expect(fieldLabel('url')).toBe('URL');
    expect(fieldLabel('method')).toBe('Method');
    expect(fieldLabel('headers[1].name')).toBe('Headers, row 2');
    expect(fieldLabel('headers')).toBe('Headers');
    expect(fieldLabel('query[0].name')).toBe('Params, row 1');
    expect(fieldLabel('body.form[2].name')).toBe('Body, form row 3');
    expect(fieldLabel('body')).toBe('Body');
    expect(fieldLabel('auth.token')).toBe('Auth');
    expect(fieldLabel('intervalSeconds')).toBe('Interval');
    expect(fieldLabel('somethingElse')).toBe('Request');
  });
});
