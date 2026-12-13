import { RequestRun } from '../../core/api/request-models';
import { RequestDraft, emptyDraft, fromRun, missingValues, newPair, toRunInput } from './request-draft';
import { isSecretLike } from './secret-names';

function draft(changes: Partial<RequestDraft> = {}): RequestDraft {
  return { ...emptyDraft(), url: 'https://api.example.com/items', ...changes };
}

function run(changes: Partial<RequestRun> = {}): RequestRun {
  return {
    id: 'r-1',
    method: 'GET',
    url: 'https://api.example.com/items',
    headers: [],
    bodyType: 'none',
    body: null,
    bodyOmitted: false,
    statusCode: 200,
    errorCode: null,
    durationMs: 84,
    ranAt: '2026-11-29T12:00:00Z',
    userId: 'alice',
    ...changes,
  };
}

describe('Secret names (the heuristic of the server, docs/request-runner.md)', () => {
  for (const name of ['Authorization', 'Cookie', 'X-Api-Key', 'access_token', 'client_secret', 'password', 'passwd', 'X-Auth', 'SESSION', 'credentials', 'X-Signature']) {
    it(`${name} is secret-like`, () => expect(isSecretLike(name)).toBe(true));
  }
  for (const name of ['Accept', 'Content-Type', 'page', 'X-Tenant']) {
    it(`${name} is not`, () => expect(isSecretLike(name)).toBe(false));
  }
});

describe('A request draft', () => {
  it('becomes the input of /run without empty rows, with secret headers marked', () => {
    const input = toRunInput(
      draft({
        method: 'POST',
        query: [newPair('page', '2'), newPair('', '')],
        headers: [newPair('Accept', 'application/json'), newPair('X-Tenant', 'acme', true), newPair('', '')],
        bodyType: 'json',
        content: '{"name":"widget"}',
        authType: 'bearer',
        token: 'tok',
      }),
    );

    expect(input).toEqual({
      method: 'POST',
      url: 'https://api.example.com/items',
      query: [{ name: 'page', value: '2' }],
      headers: [
        { name: 'Accept', value: 'application/json' },
        { name: 'X-Tenant', value: 'acme', isSecret: true },
      ],
      body: { type: 'json', content: '{"name":"widget"}' },
      auth: { type: 'bearer', token: 'tok' },
    });
  });

  it('sends a form body as pairs and basic auth as user name and password', () => {
    const input = toRunInput(
      draft({ method: 'POST', bodyType: 'form', form: [newPair('a', '1'), newPair('', '')], authType: 'basic', username: 'u', password: 'p' }),
    );

    expect(input.body).toEqual({ type: 'form', form: [{ name: 'a', value: '1' }] });
    expect(input.auth).toEqual({ type: 'basic', username: 'u', password: 'p' });
  });

  it('sends no body and no auth when none is chosen, whatever was typed before', () => {
    const input = toRunInput(draft({ bodyType: 'none', content: 'left over', authType: 'none', token: 'left over' }));

    expect(input.body).toEqual({ type: 'none' });
    expect(input.auth).toEqual({ type: 'none' });
  });

  it('loads a run of the history: the query becomes params, and values that were not stored are marked', () => {
    const loaded = fromRun(
      run({
        method: 'POST',
        url: 'https://api.example.com/items?page=2&q=a%20b&token=***',
        headers: [
          { name: 'Accept', value: 'application/json', valueStored: true },
          { name: 'Authorization', value: null, valueStored: false },
        ],
        bodyType: 'form',
        body: 'a=1&password=***',
      }),
    );

    expect(loaded.method).toBe('POST');
    expect(loaded.url).toBe('https://api.example.com/items');
    expect(loaded.query.map((p) => [p.name, p.value, p.missing])).toEqual([
      ['page', '2', false],
      ['q', 'a b', false],
      ['token', '', true],
    ]);
    expect(loaded.headers.map((p) => [p.name, p.value, p.secret, p.missing])).toEqual([
      ['Accept', 'application/json', false, false],
      ['Authorization', '', true, true],
    ]);
    expect(loaded.bodyType).toBe('form');
    expect(loaded.form.map((p) => [p.name, p.value, p.missing])).toEqual([
      ['a', '1', false],
      ['password', '', true],
    ]);
    expect(missingValues(loaded)).toEqual(['param token', 'header Authorization', 'form field password']);
  });

  it('keeps *** of a name that is not secret-like: only the server replaces values of secret names', () => {
    const loaded = fromRun(run({ url: 'https://api.example.com/?stars=***' }));

    expect(loaded.query.map((p) => [p.name, p.value, p.missing])).toEqual([['stars', '***', false]]);
  });

  it('says when a body of the history had secret values or was not stored', () => {
    const redacted = fromRun(run({ method: 'POST', bodyType: 'json', body: '{"apiKey":"***","name":"w"}' }));
    const omitted = fromRun(run({ method: 'POST', bodyType: 'json', body: null, bodyOmitted: true }));

    expect(redacted.bodyNote).toBe('redacted');
    expect(redacted.content).toBe('{"apiKey":"***","name":"w"}');
    expect(omitted.bodyNote).toBe('omitted');
    expect(missingValues(redacted)).toEqual(['body']);
    expect(missingValues(omitted)).toEqual(['body']);
  });

  it('no longer misses a value once it is typed again', () => {
    const loaded = fromRun(run({ headers: [{ name: 'Authorization', value: null, valueStored: false }] }));
    const typed = { ...loaded, headers: loaded.headers.map((h) => ({ ...h, value: 'Bearer x' })) };

    expect(missingValues(typed)).toEqual([]);
  });

  it('gives every row its own id, for tracking in lists', () => {
    const ids = [newPair(), newPair(), newPair()].map((p) => p.id);

    expect(new Set(ids).size).toBe(3);
  });
});
