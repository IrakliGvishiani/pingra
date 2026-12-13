import { previewMonitor } from './monitor-preview';
import { RequestDraft, emptyDraft, fromRun, newPair } from './request-draft';

function draft(changes: Partial<RequestDraft> = {}): RequestDraft {
  return { ...emptyDraft(), url: 'https://api.example.com/health', ...changes };
}

describe('Turning a request into a monitor', () => {
  for (const method of ['PUT', 'PATCH', 'DELETE', 'OPTIONS'] as const) {
    it(`cannot convert ${method}: monitors use GET, HEAD or POST`, () => {
      const preview = previewMonitor(draft({ method }));

      expect(preview.supported).toBe(false);
      expect(preview.unsupported).toBe(`Monitors use GET, HEAD or POST; a ${method} request cannot become a monitor.`);
    });
  }

  it('says what is carried over, and that secrets are stored encrypted', () => {
    const preview = previewMonitor(
      draft({
        method: 'POST',
        query: [newPair('page', '2')],
        headers: [newPair('Accept', 'application/json'), newPair('X-Tenant', 'acme', true), newPair('X-Api-Key', 'k')],
        bodyType: 'json',
        content: '{}',
        authType: 'bearer',
        token: 't',
      }),
    );

    expect(preview.supported).toBe(true);
    expect(preview.converted).toEqual([
      'POST https://api.example.com/health',
      'Query: page',
      'Header Accept',
      'Header X-Tenant (secret, stored encrypted)',
      'Header X-Api-Key (secret, stored encrypted)',
      'Authorization from Auth (secret, stored encrypted)',
      'Body (json)',
    ]);
    expect(preview.notConverted).toEqual([]);
    expect(preview.request.headers).toHaveLength(3);
  });

  it('leaves out what the history did not store and names it', () => {
    const loaded = fromRun({
      id: 'r-1',
      method: 'POST',
      url: 'https://api.example.com/health?page=2&token=***',
      headers: [
        { name: 'Accept', value: 'application/json', valueStored: true },
        { name: 'Authorization', value: null, valueStored: false },
      ],
      bodyType: 'json',
      body: '{"password":"***"}',
      bodyOmitted: false,
      statusCode: 200,
      errorCode: null,
      durationMs: 1,
      ranAt: '2026-11-29T12:00:00Z',
      userId: 'alice',
    });

    const preview = previewMonitor(loaded);

    expect(preview.notConverted).toEqual([
      { part: 'query:token', reason: 'The value was not stored in the history. Enter it again, or add it to the monitor.' },
      { part: 'header:Authorization', reason: 'The value was not stored in the history. Enter it again, or add it to the monitor.' },
      { part: 'body', reason: 'The body had secret values that were not stored in the history.' },
    ]);
    expect(preview.request.query).toEqual([{ name: 'page', value: '2' }]);
    expect(preview.request.headers).toEqual([{ name: 'Accept', value: 'application/json' }]);
    expect(preview.request.body).toEqual({ type: 'none' });
  });

  it('carries a value over once it was typed again', () => {
    const loaded = fromRun({
      id: 'r-1', method: 'GET', url: 'https://api.example.com/health', headers: [{ name: 'Authorization', value: null, valueStored: false }],
      bodyType: 'none', body: null, bodyOmitted: false, statusCode: 200, errorCode: null, durationMs: 1, ranAt: '2026-11-29T12:00:00Z', userId: 'a',
    });
    const typed = { ...loaded, headers: loaded.headers.map((h) => ({ ...h, value: 'Bearer x' })) };

    expect(previewMonitor(typed).notConverted).toEqual([]);
    expect(previewMonitor(typed).request.headers).toEqual([{ name: 'Authorization', value: 'Bearer x', isSecret: true }]);
  });

  it('suggests a name from the host and the path', () => {
    expect(previewMonitor(draft({ url: 'https://api.example.com/health?x=1' })).name).toBe('api.example.com/health');
    expect(previewMonitor(draft({ url: 'https://api.example.com/' })).name).toBe('api.example.com');
    expect(previewMonitor(draft({ url: 'not a url' })).name).toBe('not a url');
  });
});
