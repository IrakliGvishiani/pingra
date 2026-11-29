import { Location } from '@angular/common';
import { HttpTestingController } from '@angular/common/http/testing';
import { Component } from '@angular/core';
import { TestBed } from '@angular/core/testing';
import { provideRouter } from '@angular/router';
import { RouterTestingHarness } from '@angular/router/testing';
import { provideLocationMocks } from '@angular/common/testing';
import { Boundaries, REJECTED, accessToken, organization, page, problem, session, settle } from '../../../testing/fakes';
import { AuthService } from '../../core/auth/auth.service';
import { LinkToken } from '../../core/auth/link-token';
import { PendingInvitation } from '../../core/invitations/pending-invitation';
import { AcceptPage } from './accept-page';

const KEY = 'pingra.pending-invitation';
const PREVIEW = { organizationName: 'Acme', role: 'Member', email: 'b***@example.com', status: 'Pending' };

@Component({ template: 'elsewhere' })
class Elsewhere {}

describe('Invitation link', () => {
  let env: Boundaries;
  let http: HttpTestingController;
  let harness: RouterTestingHarness;

  beforeEach(() => {
    env = new Boundaries();
  });

  function configure(): void {
    TestBed.configureTestingModule({
      providers: [
        ...env.providers(),
        provideRouter([
          { path: 'invitations/accept', component: AcceptPage },
          { path: '**', component: Elsewhere },
        ]),
        provideLocationMocks(),
      ],
    });
    http = TestBed.inject(HttpTestingController);
  }

  async function open(url: string, user: string | null): Promise<void> {
    configure();
    const restoring = TestBed.inject(AuthService).restore();
    await settle();
    const refresh = http.expectOne('/api/v1/auth/refresh');
    if (user) {
      refresh.flush(session(accessToken(user)));
    } else {
      refresh.flush(problem('invalid_refresh_token'), REJECTED);
    }
    await restoring;
    TestBed.inject(Location).go(url);
    TestBed.inject(LinkToken).capture();
    harness = await RouterTestingHarness.create();
    await harness.navigateByUrl('/invitations/accept');
    await settle();
  }

  async function preview(body: object = PREVIEW): Promise<void> {
    const request = http.expectOne((r) => r.url === '/api/v1/invitations/preview');
    expect(request.request.method).toBe('POST');
    expect(request.request.body).toEqual({ token: 'tok-1' });
    request.flush(body);
    await stable();
  }

  async function stable(): Promise<void> {
    await settle();
    await harness.fixture.whenStable();
  }

  const element = () => harness.routeNativeElement!;
  const text = () => element().textContent!.replace(/\s+/g, ' ');
  const button = (label: string) =>
    [...element().querySelectorAll<HTMLElement>('button, a')].find((b) => b.textContent!.trim() === label);

  it('shows what the invitation is about', async () => {
    await open('/invitations/accept#token=tok-1', 'bob');
    await preview();
    expect(text()).toContain('You were invited to Acme as Member (for b***@example.com).');
    expect(text()).toContain('You are signed in as bob@example.com.');
  });

  it('keeps the token for the sign-in, in the session storage of this tab only', async () => {
    await open('/invitations/accept#token=tok-1', null);
    await preview();

    expect(button('Sign in')?.getAttribute('href')).toBe('/auth/login');
    expect(button('Create account')?.getAttribute('href')).toBe('/auth/register');
    expect(button('Accept invitation')).toBeUndefined();
    expect([...env.session.items]).toEqual([[KEY, 'tok-1']]);
    expect(env.local.items.size).toBe(0);
    expect(TestBed.inject(Location).path(true)).not.toContain('tok-1');
  });

  it('continues after the sign-in without a fragment and after a reload', async () => {
    env.session.setItem(KEY, 'tok-1');
    await open('/invitations/accept', 'bob');
    await preview();
    expect(button('Accept invitation')).toBeDefined();
  });

  it('forgets the token after accepting, and opens the organization', async () => {
    await open('/invitations/accept#token=tok-1', 'bob');
    await preview();
    button('Accept invitation')!.click();
    const request = http.expectOne('/api/v1/invitations/accept');
    expect(request.request.body).toEqual({ token: 'tok-1' });
    request.flush(organization('Member', 'acme'));
    await settle();
    http.expectOne((r) => r.url === '/api/v1/organizations').flush(page(organization('Member', 'acme')));
    await settle();

    expect(env.session.items.size).toBe(0);
    expect(TestBed.inject(Location).path()).toBe('/o/acme');
  });

  it('sends the acceptance once, even on a double click', async () => {
    await open('/invitations/accept#token=tok-1', 'bob');
    await preview();
    button('Accept invitation')!.click();
    button('Accept invitation')!.click();
    http.expectOne('/api/v1/invitations/accept');
  });

  it('explains that the invitation may belong to another account, and keeps the token', async () => {
    await open('/invitations/accept#token=tok-1', 'eve');
    await preview();
    button('Accept invitation')!.click();
    http.expectOne('/api/v1/invitations/accept').flush(problem('invitation_not_found'), { status: 404, statusText: 'x' });
    await stable();

    expect(text()).toContain('It may belong to a different account');
    expect(text()).not.toContain('Server text');
    expect(env.session.getItem(KEY)).toBe('tok-1');

    button('Use another account')!.click();
    await settle();
    http.expectOne('/api/v1/auth/logout').flush(null, { status: 204, statusText: 'x' });
    await stable();
    expect(env.session.getItem(KEY)).toBe('tok-1');
    expect(button('Sign in')).toBeDefined();
  });

  for (const [status, message] of [
    ['Expired', 'has expired'],
    ['Revoked', 'was revoked'],
    ['Accepted', 'was already accepted'],
  ]) {
    it(`cannot be accepted when it is ${status}`, async () => {
      await open('/invitations/accept#token=tok-1', 'bob');
      await preview({ ...PREVIEW, status });
      expect(text()).toContain(message);
      expect(button('Accept invitation')).toBeUndefined();
      button('Continue to Pingra')!.click();
      expect(env.session.items.size).toBe(0);
    });
  }

  it('forgets a token that leads nowhere', async () => {
    await open('/invitations/accept#token=tok-1', null);
    http
      .expectOne((r) => r.url === '/api/v1/invitations/preview')
      .flush(problem('invitation_not_found'), { status: 404, statusText: 'x' });
    await stable();
    expect(text()).toContain('This invitation was not found');
    expect(env.session.items.size).toBe(0);
  });

  it('keeps the token when the API cannot be reached, and offers a retry', async () => {
    await open('/invitations/accept#token=tok-1', null);
    http.expectOne((r) => r.url === '/api/v1/invitations/preview').error(new ProgressEvent('error'));
    await stable();
    expect(env.session.getItem(KEY)).toBe('tok-1');
    button('Try again')!.click();
    await preview();
    expect(text()).toContain('You were invited to Acme');
  });

  it('forgets the token when the user turns it down', async () => {
    await open('/invitations/accept#token=tok-1', 'bob');
    await preview();
    button('Not now')!.click();
    expect(TestBed.inject(PendingInvitation).token()).toBeNull();
    expect(env.session.items.size).toBe(0);
  });
});
