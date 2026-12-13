import { HttpTestingController } from '@angular/common/http/testing';
import { FormControl, FormGroup } from '@angular/forms';
import { TestBed } from '@angular/core/testing';
import { Subject, of, throwError } from 'rxjs';
import { Boundaries, accessToken, organization, problem } from '../../testing/fakes';
import { ApiError } from './api/api-error';
import { OrganizationApi } from './api/organization-api';
import { OrganizationSummaryDto, Role } from './api/models';
import { decodeClaims } from './auth/jwt';
import { safeReturnUrl } from './auth/return-url';
import { OrganizationAction, can, canRemove, invitableRoles } from './organizations/permissions';
import { Loadable } from './ui/loadable';
import { Submission } from './ui/submission';
import { ThemeService } from './ui/theme.service';
import { suggestSlug } from '../features/organizations/slug';

describe('decodeClaims', () => {
  it('returns user, email, flag and lifetime', () =>
    expect(decodeClaims(accessToken('alice'))).toEqual({
      userId: 'alice',
      email: 'alice@example.com',
      isPlatformAdmin: false,
      lifetimeMs: 900_000,
    }));

  it('decodes UTF-8', () => {
    const claims = JSON.stringify({ sub: 'u', email: 'zoë@example.com', iat: 1, exp: 2 });
    const payload = btoa(String.fromCharCode(...new TextEncoder().encode(claims)));
    expect(decodeClaims(`h.${payload}.s`)?.email).toBe('zoë@example.com');
  });

  for (const token of ['', 'a', 'a.b.c', `a.${btoa('{}')}.c`, `a.${btoa('null')}.c`, `a.${btoa('{"sub":1}')}.c`]) {
    it(`returns null for "${token}"`, () => expect(decodeClaims(token)).toBeNull());
  }
});

describe('safeReturnUrl', () => {
  for (const url of ['/', '/o/acme/members?x=1', '/profile']) {
    it(`accepts ${url}`, () => expect(safeReturnUrl(url)).toBe(url));
  }

  for (const url of [null, undefined, '', 'https://evil.example', '//evil.example', '/\\evil.example', 'javascript:alert(1)', 'evil', '/auth/login']) {
    it(`refuses ${url}`, () => expect(safeReturnUrl(url)).toBe('/'));
  }
});

describe('Permissions mirror docs/role-matrix.md', () => {
  const matrix: Record<OrganizationAction, Role[]> = {
    'view-invitations': ['Owner', 'Admin'],
    invite: ['Owner', 'Admin'],
    'revoke-invitation': ['Owner', 'Admin'],
    update: ['Owner'],
    'change-role': ['Owner'],
    'transfer-ownership': ['Owner'],
    delete: ['Owner'],
    'manage-monitors': ['Owner', 'Admin', 'Member'],
    'manage-channels': ['Owner', 'Admin'],
    'manage-status-pages': ['Owner', 'Admin'],
    'manage-api-keys': ['Owner', 'Admin'],
    'run-requests': ['Owner', 'Admin', 'Member'],
    'manage-request-history': ['Owner', 'Admin'],
  };
  const roles: Role[] = ['Owner', 'Admin', 'Member', 'Viewer'];

  for (const [action, allowed] of Object.entries(matrix) as [OrganizationAction, Role[]][]) {
    it(action, () => {
      expect(roles.filter((role) => can(role, action))).toEqual(allowed);
      expect(can(null, action)).toBe(false);
    });
  }

  it('invitable and removable roles', () => {
    expect(roles.map((role) => invitableRoles(role))).toEqual([['Admin', 'Member', 'Viewer'], ['Member', 'Viewer'], [], []]);
    expect(roles.map((role) => roles.filter((target) => canRemove(role, target)))).toEqual([roles, ['Member', 'Viewer'], [], []]);
  });
});

describe('Loadable', () => {
  it('shows only the answer of the latest request', async () => {
    const loadable = new Loadable<string>();
    const slow = new Subject<string>();
    const first = loadable.load(slow);
    await loadable.load(of('second'));
    slow.next('first');
    await first;
    expect(loadable.value()).toBe('second');
  });

  it('reports the error and recovers', async () => {
    const loadable = new Loadable<string>();
    expect((await loadable.load(throwError(() => new ApiError(500, 'internal_error'))))?.code).toBe('internal_error');
    expect(loadable.error()?.code).toBe('internal_error');
    await loadable.load(of('x'));
    expect([loadable.value(), loadable.error(), loadable.loading()]).toEqual(['x', null, false]);
  });
});

describe('Submission', () => {
  const create = () => {
    const form = new FormGroup({ password: new FormControl('abc') });
    return { form, submission: new Submission(form) };
  };

  it('puts field codes on the controls until the value changes', async () => {
    const { form, submission } = create();
    const error = new ApiError(400, 'validation_failed', { password: ['password_too_short'], unknown: ['x'] });
    expect(await submission.run(() => throwError(() => error))).toBeNull();
    expect(form.controls.password.errors).toEqual({ api: ['password_too_short'] });
    expect(submission.error()).toBe(error);

    form.controls.password.setValue('abcd');
    expect(form.valid).toBe(true);
  });

  it('ignores a second submit while the first one is running', async () => {
    const { submission } = create();
    const answer = new Subject<string>();
    let requests = 0;
    const send = () => (requests++, answer);
    const first = submission.run(send);
    expect(submission.busy()).toBe(true);
    expect(await submission.run(send)).toBeNull();
    answer.next('ok');
    expect(await first).toEqual({ value: 'ok' });
    expect(requests).toBe(1);
    expect(submission.busy()).toBe(false);
  });
});

describe('OrganizationApi', () => {
  it('reads all pages of a list', () => {
    TestBed.configureTestingModule({ providers: new Boundaries().providers() });
    const http = TestBed.inject(HttpTestingController);
    let result: readonly OrganizationSummaryDto[] = [];
    TestBed.inject(OrganizationApi).list().subscribe((list) => (result = list));

    for (let number = 1; number <= 3; number++) {
      const request = http.expectOne((r) => r.url === '/api/v1/organizations' && r.params.get('page') === `${number}`);
      const items = Array.from({ length: number < 3 ? 100 : 5 }, (_, i) => organization('Owner', `o-${number}-${i}`));
      request.flush({ items, page: number, pageSize: 100, totalCount: 205 });
    }

    http.verify();
    expect(new Set(result.map((o) => o.slug)).size).toBe(205);
  });

  it('fails with an ApiError', () => {
    TestBed.configureTestingModule({ providers: new Boundaries().providers() });
    let error: unknown;
    TestBed.inject(OrganizationApi).create('x', 'x').subscribe({ error: (e) => (error = e) });
    TestBed.inject(HttpTestingController)
      .expectOne('/api/v1/organizations')
      .flush(problem('slug_taken'), { status: 409, statusText: 'x' });
    expect(error).toBeInstanceOf(ApiError);
    expect((error as ApiError).code).toBe('slug_taken');
  });
});

describe('ThemeService', () => {
  for (const [stored, scheme] of [[null, 'light dark'], ['dark', 'dark'], ['light', 'light'], ['nonsense', 'light dark']] as const) {
    it(`starts with ${stored}`, () => {
      const env = new Boundaries();
      if (stored) {
        env.local.setItem('pingra.theme', stored);
      }
      TestBed.configureTestingModule({ providers: env.providers() });
      const service = TestBed.inject(ThemeService);
      TestBed.tick();
      expect(document.documentElement.style.colorScheme).toBe(scheme);

      service.select('dark');
      TestBed.tick();
      expect(document.documentElement.style.colorScheme).toBe('dark');
      expect(env.local.getItem('pingra.theme')).toBe('dark');
    });
  }
});

describe('suggestSlug', () => {
  for (const [name, slug] of [['Acme Inc.', 'acme-inc'], ['  Zoë & Söhne  ', 'zoe-sohne'], ['!!!', ''], ['x'.repeat(80), 'x'.repeat(50)]]) {
    it(`${name} -> ${slug}`, () => expect(suggestSlug(name)).toBe(slug));
  }
});
