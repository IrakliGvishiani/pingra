import { SECRET_PLACEHOLDER, secretParts, toCurl } from './curl';
import { RequestDraft, emptyDraft, newPair } from './request-draft';

// Assembled, so that the secret check of the repository does not take them for real credentials.
const TOKEN = ['tok', 'en', '-123'].join('');
const KEY = ['k', 'ey-456'].join('');

function draft(changes: Partial<RequestDraft> = {}): RequestDraft {
  return { ...emptyDraft(), url: 'https://api.example.com/items', ...changes };
}

const secretDraft = () =>
  draft({
    method: 'POST',
    query: [newPair('page', '2'), newPair('token', TOKEN)],
    headers: [newPair('Accept', 'application/json'), newPair('X-Tenant', 'acme', true)],
    bodyType: 'json',
    content: `{"name":"widget","nested":{"apiKey":"${KEY}"}}`,
    authType: 'bearer',
    token: TOKEN,
  });

describe('Copy as curl', () => {
  it('a plain GET is only the quoted URL with its encoded query', () => {
    expect(toCurl(draft({ query: [newPair('q', 'a b&c')] }), false)).toBe("curl 'https://api.example.com/items?q=a%20b%26c'");
  });

  it('appends params to a URL that has a query already', () => {
    expect(toCurl(draft({ url: 'https://api.example.com/?a=1', query: [newPair('b', '2')] }), false)).toBe("curl 'https://api.example.com/?a=1&b=2'");
  });

  it('names what is secret: auth, marked and secret-like headers, params, form fields and JSON properties', () => {
    expect(secretParts(secretDraft())).toEqual(['param token', 'header X-Tenant', 'Authorization (bearer)', 'body nested.apiKey']);
    expect(
      secretParts(draft({ method: 'POST', bodyType: 'form', form: [newPair('user', 'u'), newPair('password', 'p')], authType: 'basic', username: 'u', password: 'p' })),
    ).toEqual(['Authorization (basic)', 'form field password']);
    expect(secretParts(draft({ headers: [newPair('X-Api-Key', 'v')] }))).toEqual(['header X-Api-Key']);
  });

  it('without the secrets, every secret value is a placeholder', () => {
    const curl = toCurl(secretDraft(), false);

    expect(curl).not.toContain(TOKEN);
    expect(curl).not.toContain(KEY);
    expect(curl).not.toContain('acme');
    expect(curl).toBe(
      [
        `curl -X POST 'https://api.example.com/items?page=2&token=${SECRET_PLACEHOLDER}'`,
        "-H 'Accept: application/json'",
        `-H 'X-Tenant: ${SECRET_PLACEHOLDER}'`,
        `-H 'Authorization: Bearer ${SECRET_PLACEHOLDER}'`,
        "-H 'Content-Type: application/json'",
        `--data-raw '{"name":"widget","nested":{"apiKey":"${SECRET_PLACEHOLDER}"}}'`,
      ].join(' \\\n  '),
    );
  });

  it('with the secrets, it is the request as it is sent', () => {
    const curl = toCurl(secretDraft(), true);

    expect(curl).toContain(`token=${TOKEN}`);
    expect(curl).toContain(`-H 'Authorization: Bearer ${TOKEN}'`);
    expect(curl).toContain("-H 'X-Tenant: acme'");
    expect(curl).toContain(`--data-raw '{"name":"widget","nested":{"apiKey":"${KEY}"}}'`);
  });

  it('basic auth becomes -u with the password as placeholder', () => {
    const curl = toCurl(draft({ authType: 'basic', username: 'alice', password: 'pw' }), false);

    expect(curl).toBe(`curl 'https://api.example.com/items' \\\n  -u 'alice:${SECRET_PLACEHOLDER}'`);
  });

  it('keeps a Content-Type header of the user instead of the default of the body type', () => {
    const curl = toCurl(draft({ method: 'POST', headers: [newPair('content-type', 'application/vnd.x+json')], bodyType: 'json', content: '{}' }), false);

    expect(curl.match(/content-type/gi)).toHaveLength(1);
  });

  it('sends a form body encoded, with secret fields as placeholders', () => {
    const curl = toCurl(draft({ method: 'POST', bodyType: 'form', form: [newPair('a b', '1&2'), newPair('password', 'pw')] }), false);

    expect(curl).toContain("-H 'Content-Type: application/x-www-form-urlencoded'");
    expect(curl).toContain(`--data-raw 'a%20b=1%262&password=${SECRET_PLACEHOLDER}'`);
  });

  it('quotes single quotes for the shell', () => {
    const curl = toCurl(draft({ method: 'POST', bodyType: 'text', content: "it's" }), false);

    expect(curl).toContain(`--data-raw 'it'\\''s'`);
  });

  it('asks HEAD with --head, which does not wait for a body', () => {
    expect(toCurl(draft({ method: 'HEAD' }), false)).toBe("curl --head 'https://api.example.com/items'");
  });

  it('a JSON body that cannot be read is left out without the secrets: it may hide one', () => {
    const curl = toCurl(draft({ method: 'POST', bodyType: 'json', content: `{"password": "${KEY}"` }), false);

    expect(curl).not.toContain(KEY);
    expect(curl).toContain(`--data-raw '${SECRET_PLACEHOLDER}'`);
    expect(secretParts(draft({ method: 'POST', bodyType: 'json', content: '{' }))).toEqual(['body (not valid JSON)']);
  });
});
