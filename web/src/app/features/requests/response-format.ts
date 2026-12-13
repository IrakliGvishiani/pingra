import { fieldMessage } from '../../core/api/error-messages';

/** Text for the parts of a response. Everything here is shown as text, never as HTML. */

/** JSON (also +json types) is pretty-printed when it can be read; everything else is shown as it came. */
export function prettyBody(body: string, contentType: string | null): { text: string; json: boolean } {
  if (contentType !== null && /[/+]json\b/i.test(contentType)) {
    try {
      return { text: JSON.stringify(JSON.parse(body), null, 2), json: true };
    } catch {
      // Shown as it came.
    }
  }
  return { text: body, json: false };
}

export function formatSize(bytes: number): string {
  const units: [number, string][] = [
    [1024 * 1024, 'MB'],
    [1024, 'KB'],
  ];
  const [size, unit] = units.find(([size]) => bytes >= size) ?? [1, 'B'];
  return `${Number((bytes / size).toFixed(1))} ${unit}`;
}

/** The stable codes of a run without an answer (docs/request-runner.md). The code is shown as well. */
const RUN_ERRORS: Readonly<Record<string, string>> = {
  blocked_address: 'The address is not public. Pingra does not send requests to private, loopback or metadata addresses.',
  blocked_port: 'This port belongs to another kind of service and is blocked.',
  dns_failed: 'The host name could not be resolved.',
  connection_refused: 'Nothing accepted the connection on this port.',
  connection_failed: 'The connection failed.',
  tls_error: 'The secure connection failed, for example because of an invalid certificate.',
  timeout: 'No complete answer arrived in time.',
  too_many_redirects: 'The target redirected more often than allowed.',
  redirect_blocked: 'A redirect was not followed: to another scheme, to a URL with credentials, or with the body to another origin.',
  response_too_large: 'The headers of the answer are too large.',
  decompression_failed: 'The answer claimed a compression that it did not have.',
};

export function runErrorText(code: string): string {
  return RUN_ERRORS[code] ?? 'The request got no answer.';
}

/** Where a field error of /run or /monitor belongs, for people. */
export function fieldLabel(path: string): string {
  const row = /^(headers|query|body\.form)\[(\d+)\]/.exec(path);
  if (row) {
    const where = { headers: 'Headers, row', query: 'Params, row', 'body.form': 'Body, form row' }[row[1] as 'headers' | 'query' | 'body.form'];
    return `${where} ${Number(row[2]) + 1}`;
  }
  const top = path.split(/[.[]/)[0];
  const labels: Readonly<Record<string, string>> = {
    url: 'URL',
    method: 'Method',
    headers: 'Headers',
    query: 'Params',
    body: 'Body',
    auth: 'Auth',
    name: 'Name',
    intervalSeconds: 'Interval',
  };
  return labels[top] ?? 'Request';
}

/** Field codes whose shared text is about other features. scheme_not_allowed speaks of webhooks and monitors there. */
const REQUEST_FIELD_MESSAGES: Readonly<Record<string, string>> = {
  scheme_not_allowed: 'The request runner sends only http and https requests. Use an http or https URL.',
};

/** The text of a field code on the Requests page. */
export function requestFieldMessage(code: string): string {
  return Object.hasOwn(REQUEST_FIELD_MESSAGES, code) ? REQUEST_FIELD_MESSAGES[code] : fieldMessage(code);
}
