import { HttpClient } from '@angular/common/http';
import { HttpTestingController, TestRequest } from '@angular/common/http/testing';
import { TestBed } from '@angular/core/testing';
import { Boundaries, REJECTED, accessToken, problem, session, settle } from '../../../testing/fakes';
import { WEB_LOCKS } from '../platform/tokens';
import { AuthService, SessionEnd } from './auth.service';
import { SessionLock } from './tabs';

const REFRESH = '/api/v1/auth/refresh';

describe('AuthService', () => {
  let env: Boundaries;
  let auth: AuthService;
  let http: HttpTestingController;
  let ends: SessionEnd[];

  function start(): void {
    auth = TestBed.inject(AuthService);
    http = TestBed.inject(HttpTestingController);
    ends = [];
    auth.ended.subscribe((reason) => ends.push(reason));
  }

  beforeEach(() => {
    env = new Boundaries();
    TestBed.configureTestingModule({ providers: env.providers() });
  });

  afterEach(() => http.verify());

  async function refreshRequest(): Promise<TestRequest> {
    await settle();
    return http.expectOne(REFRESH);
  }

  async function signIn(token = accessToken()): Promise<string> {
    auth.login('alice@example.com', 'pw').subscribe();
    http.expectOne('/api/v1/auth/login').flush(session(token));
    await settle();
    return token;
  }

  describe('restore', () => {
    it('sends the cookie request with the client header and a JSON body, once', async () => {
      start();
      void auth.restore();
      void auth.restore();
      void auth.whenSessionReady();

      const { request } = await refreshRequest();
      expect(request.method).toBe('POST');
      expect(request.headers.get('X-Pingra-Client')).toBe('web');
      expect(request.headers.has('Authorization')).toBe(false);
      expect(request.body).toEqual({});
    });

    it('keeps everybody waiting until it has settled', async () => {
      start();
      let status: string | null = null;
      void auth.whenSessionReady().then((s) => (status = s));

      const request = await refreshRequest();
      expect(status).toBeNull();

      request.flush(session());
      await settle();
      expect(status).toBe('signed-in');
      expect(auth.claims()?.email).toBe('alice@example.com');
    });

    it('means signed out only when the API rejects the cookie', async () => {
      start();
      const ready = auth.whenSessionReady();
      (await refreshRequest()).flush(problem('invalid_refresh_token'), REJECTED);

      expect(await ready).toBe('signed-out');
      expect(ends).toEqual([]);
    });

    for (const [name, fail] of [
      ['a network error', (r: TestRequest) => r.error(new ProgressEvent('error'))],
      ['a 500', (r: TestRequest) => r.flush(problem('internal_error'), { status: 500, statusText: 'x' })],
      ['a 503 without a body', (r: TestRequest) => r.flush(null, { status: 503, statusText: 'x' })],
      ['a proxy page', (r: TestRequest) => r.flush('<html>', { status: 504, statusText: 'x' })],
      ['an unrelated 401', (r: TestRequest) => r.flush(problem('unauthorized'), REJECTED)],
      ['a 429', (r: TestRequest) => r.flush(problem('rate_limited'), { status: 429, statusText: 'x' })],
    ] as const) {
      it(`keeps the session open for a retry after ${name}`, async () => {
        start();
        const ready = auth.whenSessionReady();
        fail(await refreshRequest());
        expect(await ready).toBe('unavailable');

        const retried = auth.retryRestore();
        (await refreshRequest()).flush(session());
        expect(await retried).toBe('signed-in');
        expect(await auth.whenSessionReady()).toBe('signed-in');
      });
    }

    it('gives up on a hanging request instead of blocking the other tabs', async () => {
      start();
      const ready = auth.whenSessionReady();
      const request = await refreshRequest();

      env.clock.advance(15_000);

      expect(await ready).toBe('unavailable');
      expect(request.cancelled).toBe(true);
    });

    it('does not accept a token it cannot read', async () => {
      start();
      const ready = auth.whenSessionReady();
      (await refreshRequest()).flush(session('garbage'));
      expect(await ready).toBe('unavailable');
      expect(auth.isAuthenticated()).toBe(false);
    });
  });

  describe('refresh', () => {
    it('is single-flight: parallel callers share one request and one result', async () => {
      start();
      await signIn();
      const results: string[] = [];
      for (let i = 0; i < 5; i++) {
        auth.refresh().subscribe((token) => results.push(token));
      }

      const token = accessToken();
      (await refreshRequest()).flush(session(token));
      await settle();

      expect(results).toEqual(Array(5).fill(token));
    });

    it('starts a new request after the previous one has finished', async () => {
      start();
      await signIn();
      auth.refresh().subscribe();
      (await refreshRequest()).flush(session());
      await settle();

      auth.refresh().subscribe();
      (await refreshRequest()).flush(session());
    });

    it('also starts a new request after a failure', async () => {
      start();
      await signIn();
      auth.refresh().subscribe({ error: () => undefined });
      (await refreshRequest()).error(new ProgressEvent('error'));
      await settle();
      expect(auth.isAuthenticated()).toBe(true);

      auth.refresh().subscribe();
      (await refreshRequest()).flush(session());
    });

    it('happens by itself 30 seconds before the expiry', async () => {
      start();
      await signIn();
      env.clock.advance(869_999);
      await settle();
      http.expectNone(REFRESH);

      env.clock.advance(1);
      const token = accessToken();
      (await refreshRequest()).flush(session(token));
      await settle();
      expect(auth.accessToken()).toBe(token);

      env.clock.advance(870_000);
      (await refreshRequest()).flush(session());
    });

    it('does not end the session when the proactive attempt fails temporarily', async () => {
      start();
      await signIn();
      env.clock.advance(870_000);
      (await refreshRequest()).error(new ProgressEvent('error'));
      await settle();

      expect(auth.isAuthenticated()).toBe(true);
      expect(ends).toEqual([]);
    });

    it('knows that a token is too old after the device slept', async () => {
      start();
      await signIn();
      expect(auth.needsRefresh).toBe(false);
      env.clock.sleep(900_000);
      expect(auth.needsRefresh).toBe(true);
    });

    it('ends the session exactly once when it is rejected', async () => {
      start();
      await signIn();
      for (let i = 0; i < 4; i++) {
        auth.refresh().subscribe({ error: () => undefined });
      }
      (await refreshRequest()).flush(problem('invalid_refresh_token'), REJECTED);
      await settle();

      expect(ends).toEqual(['expired']);
      expect(auth.isAuthenticated()).toBe(false);
      expect(await auth.whenSessionReady()).toBe('signed-out');
    });

    it('stops the proactive refresh when the session ends', async () => {
      start();
      await signIn();
      auth.refresh().subscribe({ error: () => undefined });
      (await refreshRequest()).flush(problem('invalid_refresh_token'), REJECTED);
      await settle();

      env.clock.advance(900_000);
      await settle();
      http.expectNone(REFRESH);
    });

    it('ends the session when another tab signed in as someone else', async () => {
      start();
      await signIn();
      auth.refresh().subscribe({ error: () => undefined });
      (await refreshRequest()).flush(session(accessToken('bob')));
      await settle();

      expect(ends).toEqual(['other-account']);
      expect(auth.isAuthenticated()).toBe(false);
    });

    it('does not bring a session back that ended while the request was under way', async () => {
      start();
      await signIn();
      auth.refresh().subscribe({ error: () => undefined });
      const request = await refreshRequest();
      env.hub.open().post('signed-out');

      request.flush(session());
      await settle();

      expect(auth.isAuthenticated()).toBe(false);
      expect(ends).toEqual(['signed-out-elsewhere']);
    });

    it('does not end a new session because of the rejection of an old one', async () => {
      start();
      await signIn();
      auth.refresh().subscribe({ error: () => undefined });
      const old = await refreshRequest();
      await signIn();

      old.flush(problem('invalid_refresh_token'), REJECTED);
      await settle();

      expect(auth.isAuthenticated()).toBe(true);
      expect(ends).toEqual([]);
    });
  });

  describe('several tabs', () => {
    it('refreshes only while holding the lock that all tabs share', async () => {
      start();
      await signIn();
      let release!: () => void;
      void env.locks.request('pingra-session', () => new Promise<void>((resolve) => (release = resolve)));
      await settle();

      auth.refresh().subscribe();
      await settle();
      http.expectNone(REFRESH);

      release();
      (await refreshRequest()).flush(session());
      expect(new Set(env.locks.names)).toEqual(new Set(['pingra-session']));
    });

    it('releases the lock after a failure', async () => {
      start();
      await signIn();
      auth.refresh().subscribe({ error: () => undefined });
      (await refreshRequest()).error(new ProgressEvent('error'));
      await settle();

      let entered = false;
      await env.locks.request('pingra-session', async () => void (entered = true));
      expect(entered).toBe(true);
    });

    it('does not send the request when the user signed out while waiting for the lock', async () => {
      start();
      await signIn();
      let release!: () => void;
      void env.locks.request('pingra-session', () => new Promise<void>((resolve) => (release = resolve)));
      auth.refresh().subscribe({ error: () => undefined });
      await settle();

      env.hub.open().post('signed-out');
      release();
      await settle();

      http.expectNone(REFRESH);
    });

    it('works without Web Locks, single-flight per tab', async () => {
      TestBed.overrideProvider(WEB_LOCKS, { useValue: null });
      start();
      await signIn();
      auth.refresh().subscribe();
      auth.refresh().subscribe();
      (await refreshRequest()).flush(session());
      expect(TestBed.inject(SessionLock)).toBeTruthy();
    });

    it('tells the other tabs about a sign-out', async () => {
      start();
      await signIn();
      const heard: unknown[] = [];
      env.hub.open().listen((message) => heard.push(message));

      const done = auth.logout();
      await settle();
      const { request } = http.expectOne('/api/v1/auth/logout').flush(null, { status: 204, statusText: 'x' }) ?? { request: null };
      expect(request).toBeNull();
      await done;

      expect(heard).toEqual(['signed-out']);
      expect(ends).toEqual(['signed-out']);
      expect(auth.isAuthenticated()).toBe(false);
    });

    it('signs out when another tab did, without announcing it again', async () => {
      start();
      await signIn();
      env.hub.open().post('signed-out');

      expect(auth.isAuthenticated()).toBe(false);
      expect(ends).toEqual(['signed-out-elsewhere']);
      expect(env.hub.posted).toEqual(['signed-out']);
    });

    it('ignores unknown messages and sign-outs of nobody', async () => {
      start();
      env.hub.open().post('signed-out');
      await signIn();
      env.hub.open().post('something else');
      expect(ends).toEqual([]);
      expect(auth.isAuthenticated()).toBe(true);
    });
  });

  describe('sign-out', () => {
    it('sends the client header and a JSON body', async () => {
      start();
      await signIn();
      void auth.logout();
      await settle();
      const { request } = http.expectOne('/api/v1/auth/logout');
      expect(request.headers.get('X-Pingra-Client')).toBe('web');
      expect(request.body).toEqual({});
    });

    it('does not pretend to be signed out when the API was not reached', async () => {
      start();
      await signIn();
      const done = auth.logout();
      await settle();
      http.expectOne('/api/v1/auth/logout').error(new ProgressEvent('error'));

      await expect(done).rejects.toMatchObject({ code: 'network_error' });
      expect(auth.isAuthenticated()).toBe(true);
      expect(env.hub.posted).toEqual([]);
    });

    it('everywhere uses the access token and ends this session, too', async () => {
      start();
      const token = await signIn();
      const done = auth.logoutEverywhere();
      const request = http.expectOne('/api/v1/auth/logout-all');
      expect(request.request.headers.get('Authorization')).toBe(`Bearer ${token}`);
      request.flush(null, { status: 204, statusText: 'x' });
      await done;
      expect(ends).toEqual(['signed-out']);
      expect(env.hub.posted).toEqual(['signed-out']);
    });
  });

  it('keeps the access token out of every storage', async () => {
    start();
    const token = await signIn();
    const stores = [...env.local.items.values(), ...env.session.items.values(), ...Object.values({ ...localStorage, ...sessionStorage })];
    expect(stores.join()).not.toContain(token);
    expect(document.cookie).not.toContain(token);
  });

  describe('interceptor', () => {
    const DATA = '/api/v1/organizations';
    const get = (url = DATA) => {
      const result: { body?: unknown; status?: number; code?: string } = {};
      TestBed.inject(HttpClient)
        .get(url)
        .subscribe({ next: (body) => (result.body = body), error: (e) => ((result.status = e.status), (result.code = e.code)) });
      return result;
    };

    it('adds the token to the API and to nothing else', async () => {
      start();
      const token = await signIn();
      for (const [url, expected] of [
        [DATA, `Bearer ${token}`],
        ['/health/live', null],
        ['https://evil.example/api/v1/organizations', null],
        ['//evil.example/api/v1/organizations', null],
        ['/api/v1evil', null],
      ] as const) {
        get(url);
        expect(http.expectOne(url).request.headers.get('Authorization')).toBe(expected);
      }
    });

    it('refreshes once and retries once after a 401', async () => {
      start();
      await signIn();
      const result = get();
      http.expectOne(DATA).flush(null, REJECTED);
      const token = accessToken();
      (await refreshRequest()).flush(session(token));
      await settle();

      const retry = http.expectOne(DATA);
      expect(retry.request.headers.get('Authorization')).toBe(`Bearer ${token}`);
      retry.flush('data');
      expect(result.body).toBe('data');
    });

    it('does not retry a second time', async () => {
      start();
      await signIn();
      const result = get();
      http.expectOne(DATA).flush(null, REJECTED);
      (await refreshRequest()).flush(session());
      await settle();
      http.expectOne(DATA).flush(null, REJECTED);
      await settle();

      expect(result.status).toBe(401);
      http.expectNone(REFRESH);
      http.expectNone(DATA);
    });

    it('shares one refresh between parallel 401s and ends the session once when it is rejected', async () => {
      start();
      await signIn();
      const results = [get(), get(), get()];
      http.match(DATA).forEach((r) => r.flush(null, REJECTED));
      (await refreshRequest()).flush(problem('invalid_refresh_token'), REJECTED);
      await settle();

      expect(results.map((r) => r.code)).toEqual(Array(3).fill('invalid_refresh_token'));
      expect(ends).toEqual(['expired']);
    });

    it('uses a token that was refreshed meanwhile instead of refreshing again', async () => {
      start();
      await signIn();
      get();
      const slow = http.expectOne(DATA);
      auth.refresh().subscribe();
      const token = accessToken();
      (await refreshRequest()).flush(session(token));
      await settle();

      slow.flush(null, REJECTED);
      await settle();

      expect(http.expectOne(DATA).request.headers.get('Authorization')).toBe(`Bearer ${token}`);
    });

    it('never repeats a request in the session of somebody else', async () => {
      start();
      await signIn();
      const result = get();
      const slow = http.expectOne(DATA);
      env.hub.open().post('signed-out');
      await signIn(accessToken('bob'));

      slow.flush(null, REJECTED);
      await settle();

      expect(result.status).toBe(401);
      http.expectNone(DATA);
    });

    it('keeps the session when the refresh after a 401 fails temporarily', async () => {
      start();
      await signIn();
      const result = get();
      http.expectOne(DATA).flush(null, REJECTED);
      (await refreshRequest()).error(new ProgressEvent('error'));
      await settle();

      expect(result.code).toBe('network_error');
      expect(auth.isAuthenticated()).toBe(true);
    });

    for (const path of ['login', 'refresh', 'logout', 'register', 'me', 'change-password', 'logout-all']) {
      it(`never retries /auth/${path}`, async () => {
        start();
        await signIn();
        const result = get(`/api/v1/auth/${path}`);
        http.expectOne(`/api/v1/auth/${path}`).flush(null, REJECTED);
        await settle();

        expect(result.status).toBe(401);
        http.expectNone(REFRESH);
        expect(auth.isAuthenticated()).toBe(true);
      });
    }

    it('refreshes an expired token before the request, also for the protected auth endpoints', async () => {
      start();
      await signIn();
      env.clock.sleep(900_000);
      get('/api/v1/auth/me');
      const token = accessToken();
      (await refreshRequest()).flush(session(token));
      await settle();

      expect(http.expectOne('/api/v1/auth/me').request.headers.get('Authorization')).toBe(`Bearer ${token}`);
    });

    it('sends requests without a token when nobody is signed in, and does not refresh', async () => {
      start();
      const result = get('/api/v1/invitations/preview');
      const request = http.expectOne('/api/v1/invitations/preview');
      expect(request.request.headers.has('Authorization')).toBe(false);
      request.flush(null, REJECTED);
      await settle();
      expect(result.status).toBe(401);
      http.expectNone(REFRESH);
    });
  });
});
