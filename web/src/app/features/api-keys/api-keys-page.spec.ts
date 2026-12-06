import { HttpTestingController } from '@angular/common/http/testing';
import { Component } from '@angular/core';
import { ComponentFixture, TestBed } from '@angular/core/testing';
import { MATERIAL_ANIMATIONS } from '@angular/material/core';
import { MatDialog } from '@angular/material/dialog';
import { provideRouter } from '@angular/router';
import { Boundaries, accessToken, organization, problem, session, settle, words } from '../../../testing/fakes';
import { ApiKeyDto, Role } from '../../core/api/models';
import { AuthService } from '../../core/auth/auth.service';
import { CurrentOrganization } from '../../core/organizations/current-organization';
import { ConfirmService, Confirmation } from '../../core/ui/confirm-dialog';
import { ApiKeysPage } from './api-keys-page';

@Component({ template: '' })
class Empty {}

const ORG = '/api/v1/organizations/id-acme';
const KEYS = `${ORG}/api-keys`;
// Assembled, so that the secret check of the repository does not take it for a real key.
const KEY = ['pgr', '0123456789abcdef', 'f'.repeat(64)].join('_');

function apiKey(changes: Partial<ApiKeyDto> = {}): ApiKeyDto {
  return {
    id: 'k-1',
    name: 'CI pipeline',
    prefix: 'pgr_0123456789abcdef',
    scopes: ['monitors:read', 'results:read'],
    createdAt: '2026-11-01T10:00:00Z',
    expiresAt: null,
    lastUsedAt: null,
    revokedAt: null,
    ...changes,
  };
}

describe('API keys page', () => {
  let env: Boundaries;
  let http: HttpTestingController;
  let fixture: ComponentFixture<ApiKeysPage>;
  let asked: Confirmation[];
  let confirmed: boolean;

  async function open(role: Role = 'Owner'): Promise<void> {
    env = new Boundaries();
    asked = [];
    confirmed = true;
    TestBed.configureTestingModule({
      providers: [
        ...env.providers(),
        provideRouter([{ path: '**', component: Empty }]),
        { provide: MATERIAL_ANIMATIONS, useValue: { animationsDisabled: true } },
        { provide: ConfirmService, useValue: { ask: async (c: Confirmation) => (asked.push(c), confirmed) } },
      ],
    });
    http = TestBed.inject(HttpTestingController);
    TestBed.inject(AuthService).login('x', 'x').subscribe();
    http.expectOne('/api/v1/auth/login').flush(session(accessToken()));
    const selecting = TestBed.inject(CurrentOrganization).select('id-acme');
    http.expectOne(ORG).flush(organization(role));
    await selecting;
    fixture = TestBed.createComponent(ApiKeysPage);
    await stable();
  }

  afterEach(async () => {
    TestBed.inject(MatDialog).closeAll();
    await stable();
    http.verify();
  });

  async function stable(): Promise<void> {
    await settle();
    await fixture.whenStable();
    await settle();
  }

  const element = () => fixture.nativeElement as HTMLElement;
  const text = () => words(element());
  const dialog = () => document.querySelector<HTMLElement>('mat-dialog-container');
  const buttons = (root: HTMLElement) => [...root.querySelectorAll<HTMLButtonElement>('button')];
  const find = (label: string) => buttons(element()).find((b) => b.getAttribute('aria-label') === label || words(b) === label);
  const click = async (label: string) => {
    find(label)!.click();
    await stable();
  };
  const press = async (label: string) => {
    buttons(dialog()!).find((b) => words(b) === label)!.click();
    await stable();
  };
  const rows = () => [...element().querySelectorAll('[data-key]')].map((r) => words(r));
  const answerList = async (...keys: ApiKeyDto[]) => {
    http.expectOne((r) => r.url === KEYS && r.method === 'GET').flush(keys);
    await stable();
  };
  const type = async (name: string, value: string) => {
    const input = element().querySelector<HTMLInputElement>(`[formcontrolname=${name}]`)!;
    input.value = value;
    input.dispatchEvent(new Event('input'));
    input.dispatchEvent(new Event('blur'));
    await stable();
  };
  const tick = async (scope: string) => {
    element().querySelector<HTMLInputElement>(`[data-scope="${scope}"] input[type=checkbox]`)!.click();
    await stable();
  };
  const expiry = async (value: string) => {
    const select = element().querySelector<HTMLSelectElement>('select[formcontrolname=expiry]')!;
    select.value = value;
    select.dispatchEvent(new Event('change'));
    await stable();
  };
  const posts = () => http.match((r) => r.url === KEYS && r.method === 'POST');

  describe('for Owners and Admins', () => {
    it('lists the keys with prefix, scopes, last use and expiry, but never a secret', async () => {
      await open('Admin');
      await answerList(
        apiKey(),
        apiKey({ id: 'k-2', name: 'Deploy', prefix: 'pgr_aaaaaaaaaaaaaaaa', scopes: ['monitors:write'], lastUsedAt: '2026-11-28T12:00:00Z', expiresAt: '2027-01-31T12:00:00Z' }),
        apiKey({ id: 'k-3', name: 'Old', prefix: 'pgr_bbbbbbbbbbbbbbbb', revokedAt: '2026-11-20T00:00:00Z' }),
      );

      const [first, second, third] = rows();
      expect(first).toContain('CI pipeline');
      expect(first).toContain('pgr_0123456789abcdef');
      expect(first).toContain('monitors:read');
      expect(first).toContain('results:read');
      expect(first).toContain('Never used');
      expect(first).toContain('No expiry');
      expect(second).toContain('Last used Nov 28, 2026');
      expect(second).toContain('Expires Jan 31, 2027');
      expect(third).toContain('Revoked');
      expect(find('Revoke CI pipeline')).toBeDefined();
      expect(find('Revoke Old'), 'a revoked key cannot be revoked again').toBeUndefined();
    });

    it('marks keys that have expired', async () => {
      await open();
      await answerList(apiKey({ expiresAt: '2026-11-29T11:59:00Z' }));
      expect(rows()[0]).toContain('Expired');
      expect(find('Revoke CI pipeline')).toBeDefined();
    });

    it('says when there is no key yet', async () => {
      await open();
      await answerList();
      expect(text()).toContain('No API key yet.');
    });

    it('needs a name and at least one scope before it creates a key', async () => {
      await open();
      await answerList();
      await click('Create key');
      expect(text()).toContain('This field is required.');
      expect(text()).toContain('Choose at least one scope.');
      await type('name', 'CI pipeline');
      await click('Create key');
      expect(posts()).toEqual([]);
    });

    it('creates a key with the chosen scopes and expiry and shows it once, with a warning and a copy button', async () => {
      await open();
      await answerList();
      await type('name', ' CI pipeline ');
      await tick('monitors:read');
      await tick('results:read');
      await expiry('30');
      await click('Create key');

      const request = http.expectOne((r) => r.url === KEYS && r.method === 'POST');
      expect(request.request.body).toEqual({
        name: 'CI pipeline',
        scopes: ['monitors:read', 'results:read'],
        expiresAt: '2026-12-29T12:00:00.000Z',
      });
      request.flush({ apiKey: apiKey(), key: KEY }, { status: 201, statusText: 'Created' });
      await stable();

      expect(dialog()!.querySelector<HTMLInputElement>('input')!.value).toBe(KEY);
      expect(words(dialog()!.querySelector('[role=alert]'))).toContain('shown only once');
      document.querySelector<HTMLElement>('.cdk-overlay-backdrop')!.click();
      dialog()!.dispatchEvent(new KeyboardEvent('keydown', { key: 'Escape', keyCode: 27, bubbles: true }));
      await stable();
      expect(dialog(), 'not closed by accident').not.toBeNull();

      await press('Copy');
      expect(env.clipboard.text).toBe(KEY);
      await press('I have stored it');
      await answerList(apiKey());

      expect(dialog()).toBeNull();
      expect(document.body.textContent).not.toContain(KEY);
      expect(env.toast.messages.join()).not.toContain(KEY);
      expect([...env.local.items.values(), ...env.session.items.values()].join()).not.toContain(KEY);
      expect(element().querySelector<HTMLInputElement>('[formcontrolname=name]')!.value, 'the form starts again').toBe('');
    });

    it('sends no expiry when the key should not expire', async () => {
      await open();
      await answerList();
      await type('name', 'Forever');
      await tick('incidents:read');
      await click('Create key');
      const request = http.expectOne((r) => r.url === KEYS && r.method === 'POST');
      expect(request.request.body).toEqual({ name: 'Forever', scopes: ['incidents:read'], expiresAt: null });
      request.flush({ apiKey: apiKey(), key: KEY }, { status: 201, statusText: 'Created' });
      await stable();
      await press('I have stored it');
      await answerList(apiKey());
    });

    it('explains when the plan allows no more keys', async () => {
      await open();
      await answerList(apiKey());
      await type('name', 'Second');
      await tick('monitors:read');
      await click('Create key');
      http.expectOne((r) => r.method === 'POST').flush(problem('plan_limit_reached'), { status: 403, statusText: 'x' });
      await stable();
      expect(words(element().querySelector('form [role=alert]'))).toContain('Your plan does not allow more.');
      expect(dialog()).toBeNull();
    });

    it('revokes a key only after a confirmation', async () => {
      await open();
      await answerList(apiKey());

      confirmed = false;
      await click('Revoke CI pipeline');
      expect(asked[0].message).toContain('pgr_0123456789abcdef');
      http.expectNone((r) => r.method === 'DELETE');

      confirmed = true;
      await click('Revoke CI pipeline');
      http.expectOne((r) => r.url === `${KEYS}/k-1` && r.method === 'DELETE').flush(null, { status: 204, statusText: 'No Content' });
      await stable();
      await answerList(apiKey({ revokedAt: '2026-11-29T12:00:00Z' }));
      expect(env.toast.messages).toContain('The API key was revoked.');
      expect(rows()[0]).toContain('Revoked');
    });
  });

  for (const role of ['Member', 'Viewer'] as Role[]) {
    it(`shows a ${role} why there is nothing, and asks the server for nothing`, async () => {
      await open(role);
      expect(text()).toContain('Only Owners and Admins can manage API keys.');
      expect(find('Create key')).toBeUndefined();
      http.expectNone(KEYS);
    });
  }
});
