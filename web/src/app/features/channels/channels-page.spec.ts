import { HttpTestingController, TestRequest } from '@angular/common/http/testing';
import { Component } from '@angular/core';
import { ComponentFixture, TestBed } from '@angular/core/testing';
import { MATERIAL_ANIMATIONS } from '@angular/material/core';
import { MatDialog } from '@angular/material/dialog';
import { provideRouter } from '@angular/router';
import { Boundaries, accessToken, channel, monitor, monitorList, organization, problem, session, settle, words } from '../../../testing/fakes';
import { Role } from '../../core/api/models';
import { AuthService } from '../../core/auth/auth.service';
import { CurrentOrganization } from '../../core/organizations/current-organization';
import { ConfirmService, Confirmation } from '../../core/ui/confirm-dialog';
import { ChannelsPage } from './channels-page';

@Component({ template: '' })
class Empty {}

const ORG = '/api/v1/organizations/id-acme';
const CHANNELS = `${ORG}/channels`;
const ONE = `${CHANNELS}/c-1`;
const SECRET = 'the-secret-that-is-shown-once';
const FORBIDDEN = { status: 403, statusText: 'x' };
const CONFLICT = { status: 409, statusText: 'x' };
const NOT_FOUND = { status: 404, statusText: 'x' };
const ROLES: Role[] = ['Owner', 'Admin', 'Member', 'Viewer'];

describe('Channels page', () => {
  let env: Boundaries;
  let http: HttpTestingController;
  let fixture: ComponentFixture<ChannelsPage>;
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
    fixture = TestBed.createComponent(ChannelsPage);
    await stable();
  }

  afterEach(async () => {
    TestBed.inject(MatDialog).closeAll();
    await stable();
  });

  async function stable(): Promise<void> {
    await settle();
    await fixture.whenStable();
  }

  const element = () => fixture.nativeElement as HTMLElement;
  const clean = (e: Element | null) => words(e);
  const text = () => clean(element());
  const dialog = () => document.querySelector<HTMLElement>('mat-dialog-container');
  const buttons = (root: HTMLElement) => [...root.querySelectorAll<HTMLButtonElement>('button')];
  const find = (label: string) =>
    buttons(element()).find((b) => b.getAttribute('aria-label') === label || b.textContent!.trim() === label);
  const click = async (label: string) => {
    find(label)!.click();
    await stable();
  };
  const press = async (label: string) => {
    buttons(dialog()!).find((b) => b.textContent!.trim() === label)!.click();
    await stable();
  };
  const field = (name: string) => dialog()!.querySelector<HTMLInputElement>(`[formcontrolname=${name}]`)!;
  const type = async (name: string, value: string) => {
    field(name).value = value;
    field(name).dispatchEvent(new Event('input'));
    field(name).dispatchEvent(new Event('blur'));
    await stable();
  };
  const choose = async (control: string, label: string) => {
    dialog()!.querySelector<HTMLElement>(`mat-select[formcontrolname=${control}]`)!.click();
    await stable();
    [...document.querySelectorAll<HTMLElement>('mat-option')].find((o) => o.textContent!.trim() === label)!.click();
    await stable();
  };
  const listRequest = () => http.expectOne((r) => r.url === CHANNELS && r.method === 'GET');
  const answerList = async (...items: unknown[]) => {
    listRequest().flush({ items, page: 1, pageSize: 100, totalCount: items.length });
    await stable();
  };
  const answerMonitors = async (...names: string[]) => {
    http.expectOne((r) => r.url === `${ORG}/monitors`).flush(monitorList(names.map((name) => monitor({ id: `id-${name}`, name }))));
    await stable();
  };
  const answer = async (request: TestRequest, body: unknown) => {
    request.flush(body as object);
    await stable();
  };
  const saved = (signingSecret: string | null = null, changes = {}) => ({ channel: channel(changes), signingSecret });

  it('has loading, error with retry, and empty states', async () => {
    await open();
    expect(element().querySelector('mat-spinner')).not.toBeNull();
    listRequest().flush(problem('internal_error'), { status: 500, statusText: 'x' });
    await stable();
    await click('Try again');
    await answerList();
    expect(text()).toContain('There are no alert channels yet.');
    expect(text()).toContain('0 of 1 channels');
  });

  for (const role of ROLES) {
    it(`offers a ${role} only what the role can do`, async () => {
      await open(role);
      await answerList(channel(), channel({ id: 'c-2', name: 'Mail', type: 'Email', target: 'b***@example.com', hasSecret: false }));
      const manages = role === 'Owner' || role === 'Admin';
      for (const label of ['New channel', 'Send test to Hook', 'Edit Hook', 'Rotate the secret of Hook', 'Disable Hook', 'Delete Hook', 'Delete Mail']) {
        expect(find(label) !== undefined, label).toBe(manages);
      }
      expect(find('Rotate the secret of Mail')).toBeUndefined();
      expect(text()).toContain('https://hooks.example.com/…');
      expect(text()).toContain('b***@example.com');
    });
  }

  it('shows scope, state and the last test of a channel', async () => {
    await open('Viewer');
    await answerList(
      channel({ scope: 'Selected', monitorIds: ['a'], isEnabled: false }),
      channel({
        id: 'c-2',
        scope: 'Selected',
        monitorIds: ['a', 'b'],
        lastTest: { id: 't', status: 'Dead', attempts: 1, requestedAt: '2026-11-29T12:00:00Z', nextAttemptAt: null, sentAt: null, lastError: 'tls_failed' },
      }),
    );
    expect(text()).toContain('https://hooks.example.com/… · 1 selected monitor Webhook Disabled');
    expect(text()).toContain('2 selected monitors');
    expect(text()).toContain('Disabled');
    expect(text()).toContain('Not delivered, and not tried again: the secure connection to the receiver failed.');
  });

  describe('a new channel', () => {
    const start = async () => {
      await open();
      await answerList();
      await click('New channel');
      await answerMonitors('A', 'B');
    };

    it('is an email to a member, and has no secret', async () => {
      await start();
      await type('name', 'Mail');
      await type('target', 'bob@example.com');
      await press('Save');
      const request = http.expectOne((r) => r.url === CHANNELS && r.method === 'POST');
      expect(request.request.body).toEqual({ type: 'Email', name: 'Mail', target: 'bob@example.com', scope: 'AllMonitors', monitorIds: [] });
      await answer(request, saved(null, { name: 'Mail', type: 'Email' }));
      await answerList(channel({ name: 'Mail' }));
      expect(dialog()).toBeNull();
      expect(env.toast.messages).toEqual(['Mail was saved.']);
    });

    it('is checked while typing', async () => {
      await start();
      await choose('type', 'Webhook');
      for (const [value, message] of [
        ['hooks.example.com', 'This does not have the right format.'],
        ['http://hooks.example.com/', 'Use an HTTPS address.'],
        ['https://u:p@hooks.example.com/', 'Remove the user name and password'],
        ['', 'This field is required.'],
      ]) {
        await type('target', value);
        expect(clean(dialog()), value).toContain(message);
      }
      await press('Save');
      http.expectNone((r) => r.url === CHANNELS && r.method === 'POST');
    });

    it('shows the secret of a webhook once, with a warning, and forgets it', async () => {
      await start();
      await choose('type', 'Webhook');
      await type('name', 'Hook');
      await type('target', 'https://hooks.example.com/T0/x?token=1');
      await press('Save');
      await answer(http.expectOne((r) => r.method === 'POST'), saved(SECRET));

      expect(dialog()!.querySelector<HTMLInputElement>('input')!.value).toBe(SECRET);
      expect(clean(dialog()!.querySelector('[role=alert]'))).toContain('shown only once');
      document.querySelector<HTMLElement>('.cdk-overlay-backdrop')!.click();
      dialog()!.dispatchEvent(new KeyboardEvent('keydown', { key: 'Escape', keyCode: 27, bubbles: true }));
      await stable();
      expect(dialog(), 'not closed by accident').not.toBeNull();
      http.expectNone((r) => r.url === CHANNELS && r.method === 'GET');

      await press('Copy');
      expect(env.clipboard.text).toBe(SECRET);
      expect(clean(dialog())).toContain('Copied.');
      await press('I have stored it');
      await answerList(channel());
      expect(dialog()).toBeNull();
      expect(document.body.innerHTML).not.toContain(SECRET);
      expect(env.toast.messages.join()).not.toContain(SECRET);
      expect([...env.local.items.values(), ...env.session.items.values()].join()).not.toContain(SECRET);
      await click('Edit Hook');
      await answerMonitors();
      expect([...dialog()!.querySelectorAll('input')].map((i) => i.value).join()).not.toContain(SECRET);
    });

    it('says when copying is not possible', async () => {
      await start();
      env.clipboard.allowed = false;
      await type('name', 'Hook');
      await type('target', 'bob@example.com');
      await press('Save');
      await answer(http.expectOne((r) => r.method === 'POST'), saved(SECRET));
      await press('Copy');
      expect(clean(dialog())).toContain('Copying is not possible here.');
      await press('I have stored it');
      await answerList();
    });

    it('can be for selected monitors', async () => {
      await start();
      await type('name', 'Mail');
      await type('target', 'bob@example.com');
      expect(dialog()!.querySelector('mat-select[formcontrolname=monitorIds]')).toBeNull();
      await choose('scope', 'Only selected monitors');
      await choose('monitorIds', 'B');
      await press('Save');
      const { body } = http.expectOne((r) => r.method === 'POST').request;
      expect(body).toEqual({ type: 'Email', name: 'Mail', target: 'bob@example.com', scope: 'Selected', monitorIds: ['id-B'] });
    });

    it('shows the problems of the server at the fields', async () => {
      await start();
      await type('name', 'Mail');
      await type('target', 'stranger@example.com');
      await press('Save');
      http
        .expectOne((r) => r.method === 'POST')
        .flush(problem('validation_failed', { target: [{ code: 'target_not_a_member', message: 'x' }] }), { status: 400, statusText: 'x' });
      await stable();
      expect(clean(dialog())).toContain('Only confirmed members of this organization can receive alerts.');
      expect(clean(dialog())).not.toContain('Server text');
    });

    it('shows a reached limit in the dialog', async () => {
      await start();
      await type('name', 'Mail');
      await type('target', 'bob@example.com');
      await press('Save');
      http.expectOne((r) => r.method === 'POST').flush({ ...problem('plan_limit_reached'), limit: 1, usage: 1 }, FORBIDDEN);
      await stable();
      expect(clean(dialog())).toContain('Your plan allows 1 and 1 are in use.');
    });

    it('closes when the role does not allow it any more', async () => {
      await start();
      await type('name', 'Mail');
      await type('target', 'bob@example.com');
      await press('Save');
      http.expectOne((r) => r.method === 'POST').flush(problem('forbidden'), FORBIDDEN);
      await stable();
      http.expectOne(ORG).flush(organization('Member'));
      await stable();
      await answerList();
      expect(dialog()).toBeNull();
      expect(find('New channel')).toBeUndefined();
      expect(env.toast.messages[0]).toContain('Your role does not allow this.');
    });

    it('is not created when it is cancelled', async () => {
      await start();
      await press('Cancel');
      expect(dialog()).toBeNull();
      http.expectNone((r) => r.method === 'POST');
    });

    it('offers all monitors, however many there are', async () => {
      await open();
      await answerList();
      await click('New channel');
      const page = (from: number, count: number) => ({
        ...monitorList(Array.from({ length: count }, (_, i) => monitor({ id: `${from + i}`, name: `M${from + i}` })), 101),
      });
      http.expectOne((r) => r.url === `${ORG}/monitors` && r.params.get('page') === '1').flush(page(0, 100));
      await stable();
      http.expectOne((r) => r.url === `${ORG}/monitors` && r.params.get('page') === '2').flush(page(100, 1));
      await stable();
      await choose('scope', 'Only selected monitors');
      dialog()!.querySelector<HTMLElement>('mat-select[formcontrolname=monitorIds]')!.click();
      await stable();
      expect([...document.querySelectorAll('mat-option')].filter((o) => /^M\d+$/.test(o.textContent!.trim())).length).toBe(101);
    });
  });

  describe('an existing channel', () => {
    it('is edited without its target being shown or sent', async () => {
      await open();
      await answerList(channel());
      await click('Edit Hook');
      await answerMonitors();
      expect(field('target').value).toBe('');
      expect(clean(dialog())).toContain('Leave empty to keep https://hooks.example.com/…');
      expect(dialog()!.querySelector('[formcontrolname=type]')).toBeNull();
      await type('name', 'New');
      await press('Save');
      const request = http.expectOne(ONE);
      expect([request.request.method, request.request.body]).toEqual(['PATCH', { name: 'New' }]);
      await answer(request, channel({ name: 'New' }));
      await answerList(channel({ name: 'New' }));
      expect(dialog()).toBeNull();
      expect(text()).toContain('New');
    });

    it('gets a new target only when one is entered', async () => {
      await open();
      await answerList(channel());
      await click('Edit Hook');
      await answerMonitors();
      await type('target', 'https://hooks.example.com/…');
      expect(clean(dialog())).toContain('Enter the complete URL');
      await type('target', 'https://new.example.com/b');
      await press('Save');
      expect(http.expectOne(ONE).request.body).toEqual({ target: 'https://new.example.com/b' });
    });

    it('is disabled and enabled', async () => {
      await open();
      await answerList(channel());
      await click('Disable Hook');
      const request = http.expectOne(ONE);
      expect(request.request.body).toEqual({ isEnabled: false });
      await answer(request, channel({ isEnabled: false }));
      await answerList(channel({ isEnabled: false }));
      expect(find('Enable Hook')).toBeDefined();
      expect(find('Send test to Hook')).toBeUndefined();
      expect(env.toast.messages).toEqual(['Hook is disabled.']);
    });

    it('is deleted after a confirmation', async () => {
      await open();
      await answerList(channel());
      confirmed = false;
      await click('Delete Hook');
      http.expectNone(ONE);
      confirmed = true;
      await click('Delete Hook');
      expect(asked[1].message).toContain('will not be sent');
      const request = http.expectOne(ONE);
      expect(request.request.method).toBe('DELETE');
      request.flush(null, { status: 204, statusText: 'x' });
      await stable();
      await answerList();
      expect(env.toast.messages).toEqual(['Hook was deleted.']);
    });

    it('gets a new secret after a confirmation, which is shown once', async () => {
      await open();
      await answerList(channel());
      confirmed = false;
      await click('Rotate the secret of Hook');
      http.expectNone(`${ONE}/rotate-secret`);
      confirmed = true;
      await click('Rotate the secret of Hook');
      expect(asked[1].message).toContain('stops working at once');
      await answer(http.expectOne(`${ONE}/rotate-secret`), saved(SECRET));
      expect(dialog()!.querySelector<HTMLInputElement>('input')!.value).toBe(SECRET);
      await press('I have stored it');
      await answerList(channel());
      expect(document.body.innerHTML).not.toContain(SECRET);
    });

    it('that is gone is explained', async () => {
      await open();
      await answerList(channel());
      await click('Disable Hook');
      http.expectOne(ONE).flush(problem('channel_not_found'), NOT_FOUND);
      await stable();
      await answerList();
      expect(env.toast.messages).toEqual(['This channel does not exist any more.']);
    });
  });

  describe('a test message', () => {
    const test = (status: string, lastError: string | null = null) =>
      channel({
        lastTest: { id: 't', status: status as 'Sent', attempts: 1, requestedAt: '2026-11-29T12:00:00Z', nextAttemptAt: '2026-11-29T12:01:00Z', sentAt: null, lastError },
      });
    const send = async () => {
      await open();
      await answerList(channel());
      await click('Send test to Hook');
      const request = http.expectOne(`${ONE}/test`);
      expect(request.request.method).toBe('POST');
      await answer(request, { id: 't', status: 'Pending', attempts: 0, requestedAt: 'x', nextAttemptAt: 'x', sentAt: null, lastError: null });
      await answerList(test('Pending'));
    };
    const later = async () => {
      env.clock.advance(2_000);
      await stable();
    };

    it('is followed until it arrived', async () => {
      await send();
      expect(env.toast.messages).toEqual(['A test message to Hook is on its way.']);
      await later();
      await answerList(test('Pending'));
      await later();
      await answerList(test('Sent'));
      expect(text()).toContain('Delivered.');
      await later();
      http.expectNone((r) => r.url === CHANNELS);
    });

    it('is followed until it failed, and the reason is shown', async () => {
      await send();
      await later();
      await answerList(test('Failed', 'status_500'));
      expect(text()).toContain('the receiver answered with status 500. It is tried again. Next attempt:');
      await later();
      http.expectNone((r) => r.url === CHANNELS);
    });

    it('is not followed forever', async () => {
      await send();
      for (let i = 0; i < 8; i++) {
        await later();
        await answerList(test('Pending'));
      }
      await later();
      http.expectNone((r) => r.url === CHANNELS);
    });

    it('is not followed after the page was left', async () => {
      await send();
      fixture.destroy();
      env.clock.advance(60_000);
      await settle();
      http.expectNone((r) => r.url === CHANNELS);
    });

    for (const [code, message] of [
      ['test_too_soon', 'Please wait ten seconds between two tests of a channel.'],
      ['channel_disabled', 'This channel is disabled.'],
    ]) {
      it(`explains ${code}`, async () => {
        await open();
        await answerList(channel());
        await click('Send test to Hook');
        http.expectOne(`${ONE}/test`).flush(problem(code), CONFLICT);
        await stable();
        expect(env.toast.messages[0]).toContain(message);
      });
    }
  });
});
