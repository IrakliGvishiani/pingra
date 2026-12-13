/**
 * The name heuristic of the server (SecretNames, docs/request-runner.md "History"): a header, param, form field or JSON property
 * whose name contains one of these words is treated as a secret. Only a heuristic: a token under another name is not found.
 */
const PARTS = ['authorization', 'cookie', 'token', 'secret', 'password', 'passwd', 'key', 'auth', 'session', 'credential', 'signature'];

export function isSecretLike(name: string): boolean {
  const lower = name.toLowerCase();
  return PARTS.some((part) => lower.includes(part));
}

/** What the server stores instead of the value of a secret-like param, form field or JSON property. */
export const REDACTED = '***';
