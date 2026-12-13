/**
 * The name heuristic of the server (SecretNames, docs/request-runner.md "History"): a header, param, form field or JSON property
 * whose name contains one of these words is treated as a secret. Only a heuristic: a token under another name is not found.
 * Both sides are held to tests/contracts/secret-names.json.
 */
const PARTS = ['authorization', 'cookie', 'token', 'secret', 'password', 'passwd', 'key', 'auth', 'session', 'credential', 'signature'];

export function isSecretLike(name: string): boolean {
  // Only A-Z, as the ordinal comparison of the server: toLowerCase() would also turn the Kelvin sign into k.
  const lower = name.replace(/[A-Z]/g, (letter) => letter.toLowerCase());
  return PARTS.some((part) => lower.includes(part));
}

/** What the server stores instead of the value of a secret-like param, form field or JSON property. */
export const REDACTED = '***';
