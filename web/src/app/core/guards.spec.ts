import { HttpTestingController } from '@angular/common/http/testing';
import { TestBed } from '@angular/core/testing';
import { ActivatedRouteSnapshot, CanActivateFn, RouterStateSnapshot, UrlTree, convertToParamMap, provideRouter } from '@angular/router';
import { Boundaries, REJECTED, accessToken, organization, page, problem, session, settle } from '../../testing/fakes';
import { AuthService } from './auth/auth.service';
import { authGuard, guestGuard, platformAdminGuard } from './auth/guards';
import { homeGuard, organizationGuard } from './organizations/organization.guards';

/**
 * Each guard on its own. In the route tree one guard can cover for another, so a guard that decides too early would
 * not be noticed there.
 */
describe('Every guard waits for the session restore', () => {
  const guards: [string, CanActivateFn, { accepted: string; rejected: string }][] = [
    ['authGuard', authGuard, { accepted: 'true', rejected: '/auth/login?returnUrl=%2Fo%2Facme' }],
    ['guestGuard', guestGuard, { accepted: '/', rejected: 'true' }],
    ['homeGuard', homeGuard, { accepted: '/o/acme', rejected: '/auth/login' }],
    ['organizationGuard', organizationGuard, { accepted: 'true', rejected: '/auth/login?returnUrl=%2Fo%2Facme' }],
    // Accepted here means signed in without the flag: such a user is sent home, the page stays hidden.
    ['platformAdminGuard', platformAdminGuard, { accepted: '/', rejected: '/auth/login?returnUrl=%2Fo%2Facme' }],
  ];
  let http: HttpTestingController;
  let decision: string | null;

  async function run(guard: CanActivateFn): Promise<void> {
    TestBed.configureTestingModule({ providers: [...new Boundaries().providers(), provideRouter([])] });
    http = TestBed.inject(HttpTestingController);
    const route = { paramMap: convertToParamMap({ slug: 'acme' }) } as ActivatedRouteSnapshot;
    const state = { url: '/o/acme' } as RouterStateSnapshot;
    decision = null;
    const result = TestBed.runInInjectionContext(() => guard(route, state)) as Promise<boolean | UrlTree>;
    void result.then((value) => (decision = value.toString()));
    await settle();
  }

  async function serve(): Promise<void> {
    for (let i = 0; i < 3; i++) {
      http.match((r) => r.url === '/api/v1/organizations').forEach((r) => r.flush(page(organization())));
      http.match('/api/v1/organizations/id-acme').forEach((r) => r.flush(organization()));
      await settle();
    }
  }

  for (const [name, guard, expected] of guards) {
    it(`${name} does not decide while the restore is pending`, async () => {
      await run(guard);
      expect(decision).toBeNull();
      http.expectOne('/api/v1/auth/refresh');
    });

    it(`${name} decides after an accepted restore`, async () => {
      await run(guard);
      http.expectOne('/api/v1/auth/refresh').flush(session());
      await settle();
      await serve();
      expect(decision).toBe(expected.accepted);
    });

    it(`${name} decides after a rejected restore`, async () => {
      await run(guard);
      http.expectOne('/api/v1/auth/refresh').flush(problem('invalid_refresh_token'), REJECTED);
      await settle();
      expect(decision).toBe(expected.rejected);
    });

    it(`${name} leads to the retry page when the API cannot be reached`, async () => {
      await run(guard);
      http.expectOne('/api/v1/auth/refresh').error(new ProgressEvent('error'));
      await settle();
      expect(decision).toBe('/unavailable?returnUrl=%2Fo%2Facme');
      expect(TestBed.inject(AuthService).isAuthenticated()).toBe(false);
    });
  }

  it('platformAdminGuard lets a platform admin in; the API checks the flag again on every request', async () => {
    await run(platformAdminGuard);
    http.expectOne('/api/v1/auth/refresh').flush(session(accessToken('root', true)));
    await settle();
    expect(decision).toBe('true');
  });

  it('organizationGuard keeps the session when the organizations cannot be loaded', async () => {
    await run(organizationGuard);
    http.expectOne('/api/v1/auth/refresh').flush(session());
    await settle();
    http.expectOne((r) => r.url === '/api/v1/organizations').error(new ProgressEvent('error'));
    await settle();
    expect(decision).toBe('/unavailable?returnUrl=%2Fo%2Facme');
    expect(TestBed.inject(AuthService).isAuthenticated()).toBe(true);
  });
});
