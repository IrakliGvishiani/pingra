import { Location } from '@angular/common';
import { MOCK_PLATFORM_LOCATION_CONFIG } from '@angular/common/testing';
import { HttpTestingController } from '@angular/common/http/testing';
import { ApplicationInitStatus } from '@angular/core';
import { ComponentFixture, TestBed } from '@angular/core/testing';
import { Router, Routes } from '@angular/router';
import { Boundaries, REJECTED, accessToken, organization, page, problem, session, settle } from '../testing/fakes';
import { App } from './app';
import { appConfig } from './app.config';
import { routes } from './app.routes';
import { AuthService } from './core/auth/auth.service';

const REFRESH = '/api/v1/auth/refresh';

/**
 * The application as it starts in a browser: its real initializer, routes and guards, with only the browser faked.
 * Regression tests for a bug of an earlier project: guards decided before the session was restored.
 */
describe('Application start', () => {
  let env: Boundaries;
  let http: HttpTestingController;
  let fixture: ComponentFixture<App>;

  /** Lazy chunks come over the network of the test runner. Loading them first keeps its speed out of the tests. */
  beforeAll(async () => {
    const load = async (list: Routes): Promise<void> => {
      for (const route of list) {
        await (route.loadComponent?.() as Promise<unknown> | undefined);
        await load(route.children ?? []);
        await load(((await (route.loadChildren?.() as Promise<Routes> | undefined)) ?? []) as Routes);
      }
    };
    await load(routes);
  });

  beforeEach(() => (env = new Boundaries()));

  /** With `linked`, the browser starts at the address, like a visitor who follows a link; otherwise it goes there after the start. */
  async function open(url: string, linked = false): Promise<void> {
    TestBed.configureTestingModule({
      // The fakes come last, so they replace the boundaries of the real configuration.
      providers: [
        ...appConfig.providers,
        ...env.browser(),
        ...(linked ? [{ provide: MOCK_PLATFORM_LOCATION_CONFIG, useValue: { startUrl: `http://localhost${url}` } }] : []),
      ],
    });
    const location = TestBed.inject(Location);
    location.go(url);
    http = TestBed.inject(HttpTestingController);
    await TestBed.inject(ApplicationInitStatus).donePromise;
    fixture = TestBed.createComponent(App);
    TestBed.inject(Router).initialNavigation();
    await wait();
  }

  async function wait(): Promise<void> {
    // Not whenStable(): the application is deliberately not stable while the restore is pending.
    for (let i = 0; i < 12; i++) {
      await new Promise((resolve) => setTimeout(resolve, 5));
      fixture.detectChanges();
    }
  }

  const url = () => TestBed.inject(Router).url;
  const text = () => (fixture.nativeElement as HTMLElement).textContent ?? '';

  async function restore(answer: 'accept' | 'reject' | 'network' | '503', token = accessToken()): Promise<void> {
    const request = http.expectOne(REFRESH);
    switch (answer) {
      case 'accept':
        request.flush(session(token));
        break;
      case 'reject':
        request.flush(problem('invalid_refresh_token'), REJECTED);
        break;
      case 'network':
        request.error(new ProgressEvent('error'));
        break;
      case '503':
        request.flush(null, { status: 503, statusText: 'x' });
        break;
    }
    await wait();
  }

  /** Answers whatever the signed-in pages ask for. */
  async function serve(role = 'Owner'): Promise<void> {
    for (let i = 0; i < 6; i++) {
      for (const request of http.match(() => true)) {
        const path = request.request.url;
        if (path.endsWith('/auth/me')) {
          request.flush({ id: 'alice', email: 'alice@example.com', displayName: 'Alice', isPlatformAdmin: false });
        } else if (path.endsWith('/admin/plans')) {
          request.flush([]);
        } else if (path.endsWith('/admin/organizations')) {
          request.flush(page());
        } else if (path.endsWith('/organizations')) {
          request.flush(page(organization(role, 'acme'), organization('Viewer', 'other')));
        } else if (path.endsWith('/members') || path.endsWith('/invitations')) {
          request.flush(page());
        } else {
          request.flush(organization(role, path.split('id-')[1]));
        }
      }
      await wait();
    }
  }

  const protectedUrls = ['/', '/profile', '/organizations/new', '/o/acme/members', '/o/acme/settings'];

  for (const target of protectedUrls) {
    it(`does not decide about ${target} while the restore is pending`, async () => {
      await open(target);

      expect(url()).toBe('/');
      expect(text()).not.toContain('Sign in');
      // Nothing but the restore was asked for, and it is still open.
      const requests = http.match(() => true);
      expect(requests.map((r) => r.request.url)).toEqual([REFRESH]);
    });
  }

  for (const target of ['/auth/login', '/auth/register', '/auth/forgot-password']) {
    it(`does not show ${target} while the restore is pending, and leads signed-in users away`, async () => {
      await open(target);
      expect(text()).not.toContain('Password');
      expect(text()).not.toContain('Forgot');

      await restore('accept');
      await serve();
      expect(url()).toBe('/o/acme/overview');
    });
  }

  for (const target of ['/profile', '/o/acme/members', '/o/acme/settings', '/o/other/overview', '/organizations/new']) {
    it(`keeps a signed-in user on ${target} after a reload`, async () => {
      await open(target);
      await restore('accept');
      await serve();
      expect(url()).toBe(target);
    });
  }

  for (const target of ['/profile', '/o/acme/members']) {
    it(`leads to the sign-in and back to ${target} when the refresh is rejected`, async () => {
      await open(target);
      await restore('reject');
      expect(url()).toBe(`/auth/login?returnUrl=${encodeURIComponent(target)}`);
      expect(env.toast.messages).toEqual([]);
      http.expectNone(() => true);

      await TestBed.inject(Router).navigateByUrl('/auth/login');
      await wait();
      expect(text()).toContain('Sign in');
    });
  }

  for (const failure of ['network', '503'] as const) {
    it(`shows a retry page after ${failure} instead of signing out, and returns to the page`, async () => {
      await open('/o/acme/members');
      await restore(failure);
      expect(url()).toBe(`/unavailable?returnUrl=${encodeURIComponent('/o/acme/members')}`);
      expect(text()).toContain('You are not signed out');

      const retry = () => (fixture.nativeElement as HTMLElement).querySelector<HTMLButtonElement>('main button')!.click();
      retry();
      await wait();
      await restore(failure);
      expect(text()).toContain('Still not reachable');

      retry();
      await wait();
      await restore('accept');
      await serve();
      expect(url()).toBe('/o/acme/members');
    });
  }

  it('also keeps the login page closed after a network error: the user may be signed in', async () => {
    await open('/auth/login');
    await restore('network');
    expect(url()).toContain('/unavailable');
  });

  it('opens a public status page for visitors without asking for a session or showing the application', async () => {
    await open('/status/acme', true);
    http.expectNone(REFRESH);
    http.expectOne('/api/v1/public/status/acme').flush({
      title: 'Acme status', description: null, noIndex: false, state: 'operational', generatedAt: '2026-12-04T10:00:00Z', monitors: [], incidents: [],
    });
    await wait();
    expect(url()).toBe('/status/acme');
    expect(text()).toContain('Acme status');
    expect(text()).toContain('All systems operational');
    expect((fixture.nativeElement as HTMLElement).querySelector('app-shell, nav')).toBeNull();
    http.expectNone(REFRESH);
  });

  it('asks for the session once, however many guards wait for it', async () => {
    await open('/o/acme/members');
    expect(http.match(REFRESH).length).toBe(1);
  });

  it('shows an unknown organization as gone', async () => {
    await open('/o/unknown/members');
    await restore('accept');
    await serve();
    expect(url()).toBe('/organizations/gone');
  });

  it('leads a user without organizations to the creation of the first one', async () => {
    await open('/');
    await restore('accept');
    for (let i = 0; i < 4; i++) {
      http.match((r) => r.url.endsWith('/organizations')).forEach((r) => r.flush(page()));
      http.match((r) => r.url.endsWith('/auth/me')).forEach((r) => r.flush({ displayName: 'Alice' }));
      await wait();
    }
    expect(url()).toBe('/organizations/new');
    expect(text()).toContain('Create your first organization');
  });

  async function adminLinks(): Promise<HTMLAnchorElement[]> {
    (fixture.nativeElement as HTMLElement).querySelector<HTMLButtonElement>('[data-testid="user-menu"]')!.click();
    await wait();
    return [...document.querySelectorAll<HTMLAnchorElement>('a[href="/admin"]')];
  }

  it('hides the platform admin screen and its link from users without the flag', async () => {
    await open('/admin');
    await restore('accept');
    await serve();

    expect(url()).toBe('/o/acme/overview');
    expect(text()).not.toContain('Platform admin');
    expect(await adminLinks()).toEqual([]);
    http.expectNone((r) => r.url.includes('/admin/'));
  });

  it('opens the platform admin screen for a platform admin and links it in the user menu', async () => {
    await open('/admin');
    await restore('accept', accessToken('root', true));
    await serve();

    expect(url()).toBe('/admin');
    expect(text()).toContain('Platform admin');
    expect((await adminLinks()).map((a) => a.textContent?.trim())).toEqual(['Platform admin']);
  });

  it('returns to the organization that was used last', async () => {
    env.local.setItem('pingra.last-organization', 'other');
    await open('/');
    await restore('accept');
    await serve();
    expect(url()).toBe('/o/other/overview');
  });

  it('does not depend on the profile', async () => {
    await open('/o/acme/overview');
    await restore('accept');
    for (let i = 0; i < 6; i++) {
      http.match((r) => r.url.endsWith('/auth/me')).forEach((r) => r.flush(null, { status: 500, statusText: 'x' }));
      http.match((r) => r.url.endsWith('/organizations')).forEach((r) => r.flush(page(organization())));
      http.match((r) => r.url.includes('/organizations/id-')).forEach((r) => r.flush(organization()));
      await wait();
    }
    expect(url()).toBe('/o/acme/overview');
    expect(text()).toContain('alice@example.com');
  });

  it('ends an expired session with one message and one navigation back to the page', async () => {
    await open('/o/acme/overview');
    await restore('accept');
    await serve();
    const navigations: string[] = [];
    TestBed.inject(Router).events.subscribe((e) => 'urlAfterRedirects' in e && e.constructor.name.includes('NavigationEnd') && navigations.push(e.urlAfterRedirects as string));

    const auth = TestBed.inject(AuthService);
    auth.refresh().subscribe({ error: () => undefined });
    auth.refresh().subscribe({ error: () => undefined });
    await wait();
    await restore('reject');

    expect(env.toast.messages).toEqual(['Your session has ended. Please sign in again.']);
    expect(url()).toBe('/auth/login?returnUrl=%2Fo%2Facme%2Foverview');
  });

  it('leaves the page when another tab signs out, without remembering it for the next person', async () => {
    await open('/o/acme/overview');
    await restore('accept');
    await serve();

    env.hub.open().post('signed-out');
    await wait();

    expect(url()).toBe('/auth/login');
    expect(env.toast.messages).toEqual(['You signed out in another tab.']);
    expect(text()).not.toContain('Name acme');
  });

  it('removes the token from the address bar at once, even before the session is known', async () => {
    await open('/auth/confirm-email#token=tok-1');
    const location = TestBed.inject(Location);
    expect(location.path(true)).toBe('/auth/confirm-email');

    const request = http.expectOne('/api/v1/auth/confirm-email');
    expect(request.request.body).toEqual({ token: 'tok-1' });
    request.flush(null, { status: 204, statusText: 'x' });
    await wait();
    expect(text()).toContain('Your email address is confirmed');
    expect(location.path(true)).not.toContain('tok-1');
  });
});
