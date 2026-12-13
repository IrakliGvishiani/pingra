import { HttpTestingController, TestRequest } from '@angular/common/http/testing';
import { Component } from '@angular/core';
import { ComponentFixture, TestBed } from '@angular/core/testing';
import { MATERIAL_ANIMATIONS } from '@angular/material/core';
import { MatDialog } from '@angular/material/dialog';
import { provideRouter } from '@angular/router';
import { Boundaries, accessToken, monitor, organization, problem, session, settle, words } from '../../../testing/fakes';
import { Role } from '../../core/api/models';
import { RequestRun, RequestRunListItem, RunResult } from '../../core/api/request-models';
import { AuthService } from '../../core/auth/auth.service';
import { CurrentOrganization } from '../../core/organizations/current-organization';
import { ConfirmService, Confirmation } from '../../core/ui/confirm-dialog';
import { SECRET_PLACEHOLDER } from './curl';
import { RequestsPage } from './requests-page';

@Component({ template: '' })
class Empty {}

const ORG = '/api/v1/organizations/id-acme';
const REQUESTS = `${ORG}/requests`;
// Assembled, so that the secret check of the repository does not take it for a real credential.
const TOKEN = ['tok', 'en', '-123'].join('');

function result(changes: Partial<RunResult> = {}): RunResult {
  return {
    statusCode: 200,
    reason: 'OK',
    timings: { totalMs: 84, headersMs: 80, bodyMs: 4 },
    size: 16,
    truncated: false,
    redirects: [],
    headers: [{ name: 'Content-Type', value: 'application/json' }],
    headersTruncated: false,
    contentType: 'application/json',
    body: '{"created":true}',
    bodyNotShown: null,
    error: null,
    ...changes,
  };
}

function item(changes: Partial<RequestRunListItem> = {}): RequestRunListItem {
  return {
    id: 'r-1',
    method: 'GET',
    url: 'https://api.example.com/items',
    statusCode: 200,
    errorCode: null,
    durationMs: 84,
    ranAt: '2026-11-29T11:00:00Z',
    userId: 'alice',
    ...changes,
  };
}

function stored(changes: Partial<RequestRun> = {}): RequestRun {
  return { ...item(), headers: [], bodyType: 'none', body: null, bodyOmitted: false, ...changes };
}

describe('Requests page', () => {
  let env: Boundaries;
  let http: HttpTestingController;
  let fixture: ComponentFixture<RequestsPage>;
  let asked: Confirmation[];
  let confirmed: boolean;

  async function open(role: Role = 'Member', history: RequestRunListItem[] = []): Promise<void> {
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
    http.expectOne('/api/v1/auth/login').flush(session(accessToken('alice')));
    const selecting = TestBed.inject(CurrentOrganization).select('id-acme');
    http.expectOne(ORG).flush(organization(role));
    await selecting;
    fixture = TestBed.createComponent(RequestsPage);
    await stable();
    if (role !== 'Viewer') {
      await answerHistory(...history);
    }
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
  const find = (label: string, root = element()) =>
    buttons(root).find((b) => b.getAttribute('aria-label') === label || words(b) === label);
  const click = async (label: string, root = element()) => {
    const button = find(label, root);
    expect(button, label).toBeTruthy();
    button!.click();
    await stable();
  };
  const tab = async (label: string, root = element()) => {
    const tabs = [...root.querySelectorAll<HTMLElement>('[role=tab]')];
    tabs.find((t) => words(t) === label)!.click();
    await stable();
  };
  const type = async (selector: string, value: string, root: HTMLElement = element()) => {
    const input = root.querySelector<HTMLInputElement | HTMLTextAreaElement>(selector)!;
    expect(input, selector).toBeTruthy();
    input.value = value;
    input.dispatchEvent(new Event('input'));
    await stable();
  };
  const choose = async (selector: string, value: string, root: HTMLElement = element()) => {
    const select = root.querySelector<HTMLSelectElement>(selector)!;
    select.value = value;
    select.dispatchEvent(new Event('change'));
    await stable();
  };
  const answerHistory = async (...items: RequestRunListItem[]) => {
    http.expectOne((r) => r.url === `${REQUESTS}/history` && r.method === 'GET').flush({ items, page: 1, pageSize: 50, totalCount: items.length });
    await stable();
  };
  const runs = () => http.match((r) => r.url === `${REQUESTS}/run` && r.method === 'POST');
  const send = async (): Promise<TestRequest> => {
    await click('Send');
    const [request] = runs();
    expect(request).toBeTruthy();
    return request;
  };
  const answer = async (request: TestRequest, changes: Partial<RunResult> = {}) => {
    request.flush({ historyId: 'r-9', result: result(changes) });
    await stable();
    await answerHistory();
  };
  const response = () => element().querySelector<HTMLElement>('[data-response]');
  const history = () => [...element().querySelectorAll<HTMLElement>('[data-run]')];

  describe('roles', () => {
    it('is not offered to a Viewer, and nothing is loaded', async () => {
      await open('Viewer');

      expect(text()).toContain('Only Owners, Admins and Members can send requests.');
      expect(find('Send')).toBeUndefined();
      http.expectNone(`${REQUESTS}/history`);
    });

    for (const role of ['Owner', 'Admin', 'Member'] as const) {
      it(`is offered to a ${role}`, async () => {
        await open(role);
        expect(find('Send')).toBeTruthy();
      });
    }
  });

  describe('sending', () => {
    it('sends what was typed and shows status, time, size and the pretty-printed JSON body', async () => {
      await open();
      await choose('[data-method]', 'POST');
      await type('[data-url]', 'https://api.example.com/items');
      await tab('Params');
      await click('Add param');
      await type('[data-pairs=query] [data-pair]:nth-child(1) [data-name]', 'page');
      await type('[data-pairs=query] [data-pair]:nth-child(1) [data-value]', '2');
      await tab('Headers');
      await click('Add header');
      await type('[data-pairs=headers] [data-pair]:nth-child(1) [data-name]', 'X-Tenant');
      await type('[data-pairs=headers] [data-pair]:nth-child(1) [data-value]', 'acme');
      element().querySelector<HTMLInputElement>('[data-pairs=headers] [data-pair]:nth-child(1) [data-secret] input')!.click();
      await stable();
      await tab('Body');
      await choose('[data-body-type]', 'json');
      await type('[data-content]', '{"name":"widget"}');
      await tab('Auth');
      await choose('[data-auth-type]', 'bearer');
      await type('[data-token]', TOKEN);

      const request = await send();

      expect(request.request.body).toEqual({
        method: 'POST',
        url: 'https://api.example.com/items',
        query: [{ name: 'page', value: '2' }],
        headers: [{ name: 'X-Tenant', value: 'acme', isSecret: true }],
        body: { type: 'json', content: '{"name":"widget"}' },
        auth: { type: 'bearer', token: TOKEN },
      });
      await answer(request);

      expect(words(response()!.querySelector('[data-status]'))).toBe('200 OK');
      expect(words(response()!.querySelector('[data-time]'))).toBe('84 ms');
      expect(words(response()!.querySelector('[data-size]'))).toBe('16 B');
      expect(response()!.querySelector('[data-body]')!.textContent).toBe('{\n  "created": true\n}');
    });

    it('sends with Ctrl+Enter from the URL field', async () => {
      await open();
      await type('[data-url]', 'https://api.example.com/');
      element().querySelector('[data-url]')!.dispatchEvent(new KeyboardEvent('keydown', { key: 'Enter', ctrlKey: true, bubbles: true }));
      await stable();

      const [request] = runs();
      expect(request).toBeTruthy();
      await answer(request);
    });

    it('shows a loading state, and Cancel aborts the request', async () => {
      await open();
      await type('[data-url]', 'https://slow.example.com/');
      const request = await send();

      expect(text()).toContain('Sending…');
      expect(find('Send')).toBeUndefined();

      await click('Cancel');

      expect(request.cancelled).toBe(true);
      expect(text()).not.toContain('Sending…');
      expect(text()).toContain('The request was cancelled.');
      expect(find('Send')).toBeTruthy();
      await answerHistory();
    });

    it('cancels with Escape while sending', async () => {
      await open();
      await type('[data-url]', 'https://slow.example.com/');
      const request = await send();
      element().querySelector('[data-url]')!.dispatchEvent(new KeyboardEvent('keydown', { key: 'Escape', bubbles: true }));
      await stable();

      expect(request.cancelled).toBe(true);
      expect(text()).toContain('The request was cancelled.');
      await answerHistory();
    });

    it('renders an HTML body as text: no element of the answer reaches the page', async () => {
      await open();
      await type('[data-url]', 'https://api.example.com/');
      const html = '<img src="x" onerror="alert(1)"><a href="https://evil.example/">click</a><script>alert(2)</script>';
      await answer(await send(), { contentType: 'text/html', body: html, size: html.length });

      const body = response()!.querySelector('[data-body]')!;
      expect(body.textContent).toBe(html);
      expect(response()!.querySelector('img, a, script, iframe')).toBeNull();
    });

    it('says when the body was truncated, and when it is binary or empty', async () => {
      await open();
      await type('[data-url]', 'https://api.example.com/');
      await answer(await send(), { truncated: true, size: 1048576, contentType: 'text/plain', body: 'x' });
      expect(words(response())).toContain('The answer was longer than the limit; only the first 1 MB was read.');

      await answer(await send(), { body: null, bodyNotShown: 'binary', contentType: 'image/png', size: 2048 });
      expect(words(response())).toContain('Not shown: binary content (image/png, 2 KB).');
      expect(response()!.querySelector('[data-body]')).toBeNull();

      await answer(await send(), { body: null, bodyNotShown: 'empty', size: 0 });
      expect(words(response())).toContain('The answer has no body.');
    });

    it('shows the response headers and the redirects as text', async () => {
      await open();
      await type('[data-url]', 'https://api.example.com/');
      await answer(await send(), {
        headers: [{ name: 'Set-Cookie', value: '<b>a</b>=1' }],
        headersTruncated: true,
        redirects: [{ statusCode: 302, location: 'https://api.example.com/<i>next</i>' }],
      });

      await tab('Headers', response()!);
      expect([...response()!.querySelectorAll('[data-header-row]')].map((r) => words(r))).toEqual(['Set-Cookie <b>a</b>=1']);
      expect(words(response())).toContain('More headers were sent than are shown.');

      await tab('Redirects (1)', response()!);
      expect([...response()!.querySelectorAll('[data-redirect]')].map((r) => words(r))).toEqual(['302 https://api.example.com/<i>next</i>']);
      expect(response()!.querySelector('a, b, i')).toBeNull();
    });

    it('shows a failed run with its stable code', async () => {
      await open();
      await type('[data-url]', 'http://10.0.0.1/');
      await answer(await send(), { statusCode: null, reason: null, size: null, headers: [], body: null, contentType: null, error: { code: 'blocked_address', message: 'Server text.' } });

      const error = response()!.querySelector('[data-run-error]')!;
      expect(error.getAttribute('role')).toBe('alert');
      expect(words(error)).toContain('The address is not public');
      expect(error.querySelector('code')!.textContent).toBe('blocked_address');
      expect(words(response())).not.toContain('Server text.');
    });

    it('lists the field errors of invalid input with their codes', async () => {
      await open();
      await type('[data-url]', 'ftp://x/');
      const request = await send();
      request.flush(
        problem('validation_failed', {
          url: [{ code: 'scheme_not_allowed', message: 'x' }],
          'headers[0].name': [{ code: 'forbidden_header', message: 'x' }],
        }),
        { status: 400, statusText: 'Bad Request' },
      );
      await stable();

      const errors = element().querySelector('[data-field-errors]')!;
      expect(errors.getAttribute('role')).toBe('alert');
      expect([...errors.querySelectorAll('li')].map((li) => words(li))).toEqual([
        'URL: The request runner sends only http and https requests. Use an http or https URL. scheme_not_allowed',
        'Headers, row 1: This header cannot be set. forbidden_header',
      ]);
      expect(response()).toBeNull();
    });

    it('says when the limit of runs is reached', async () => {
      await open();
      await type('[data-url]', 'https://api.example.com/');
      (await send()).flush(problem('rate_limited'), { status: 429, statusText: 'Too Many Requests' });
      await stable();

      expect(words(element().querySelector('[data-field-errors]'))).toContain('Too many requests. Please wait a moment and try again. rate_limited');
    });
  });

  describe('history', () => {
    it('lists the runs, newest first, as text', async () => {
      await open('Member', [
        item({ id: 'r-2', method: 'POST', url: 'https://api.example.com/<b>x</b>', statusCode: 201 }),
        item({ id: 'r-1', errorCode: 'timeout', statusCode: null, durationMs: 20000 }),
      ]);

      expect(history().map((r) => words(r.querySelector('[data-summary]')))).toEqual([
        'POST https://api.example.com/<b>x</b> 201 84 ms',
        'GET https://api.example.com/items timeout 20000 ms',
      ]);
      expect(element().querySelector('aside b')).toBeNull();
    });

    it('loads a run into the editor and asks for the values that were not stored', async () => {
      await open('Member', [item()]);
      await click('Load GET https://api.example.com/items');
      http.expectOne(`${REQUESTS}/history/r-1`).flush(
        stored({ url: 'https://api.example.com/items?token=***', headers: [{ name: 'Authorization', value: null, valueStored: false }] }),
      );
      await stable();

      expect(element().querySelector<HTMLInputElement>('[data-url]')!.value).toBe('https://api.example.com/items');
      expect(words(element().querySelector('[data-missing]'))).toContain('Not stored in the history: param token, header Authorization.');

      await click('Send');
      expect(runs()).toHaveLength(0);
      expect(element().querySelector('[data-missing]')!.getAttribute('role')).toBe('alert');

      await tab('Params');
      await type('[data-pairs=query] [data-pair]:nth-child(1) [data-value]', 'a');
      await tab('Headers');
      await type('[data-pairs=headers] [data-pair]:nth-child(1) [data-value]', 'Bearer b');
      expect(element().querySelector('[data-missing]')).toBeNull();
      await answer(await send());
    });

    it('lets a Member delete only their own runs, and not clear the history', async () => {
      await open('Member', [item({ id: 'r-2', userId: 'bob' }), item({ id: 'r-1', userId: 'alice', url: 'https://mine.example.com/' })]);

      expect(history().map((r) => !!find('Delete run GET https://mine.example.com/', r) || !!r.querySelector('[data-delete]'))).toEqual([false, true]);
      expect(find('Clear history')).toBeUndefined();

      await click('Delete run GET https://mine.example.com/');
      expect(asked[0].title).toBe('Delete this run?');
      http.expectOne((r) => r.url === `${REQUESTS}/history/r-1` && r.method === 'DELETE').flush(null, { status: 204, statusText: 'No Content' });
      await stable();
      await answerHistory(item({ id: 'r-2', userId: 'bob' }));
      expect(history()).toHaveLength(1);
    });

    for (const role of ['Owner', 'Admin'] as const) {
      it(`lets an ${role} delete any run and clear the history after a confirmation`, async () => {
        await open(role, [item({ id: 'r-2', userId: 'bob' })]);

        expect(find('Delete run GET https://api.example.com/items')).toBeTruthy();
        confirmed = false;
        await click('Clear history');
        http.expectNone((r) => r.method === 'DELETE');

        confirmed = true;
        await click('Clear history');
        expect(asked[1].message).toContain('every run of the organization');
        http.expectOne((r) => r.url === `${REQUESTS}/history` && r.method === 'DELETE').flush(null, { status: 204, statusText: 'No Content' });
        await stable();
        await answerHistory();
        expect(text()).toContain('No requests yet.');
      });
    }

    it('says when the server refuses a delete with its reason', async () => {
      await open('Member', [item()]);
      await click('Delete run GET https://api.example.com/items');
      http.expectOne((r) => r.method === 'DELETE').flush(problem('forbidden'), { status: 403, statusText: 'Forbidden' });
      await stable();
      // The server decides: the role is loaded again.
      http.expectOne(ORG).flush(organization('Member'));
      await stable();
      await answerHistory(item());

      expect(env.toast.messages).toContain('Your role does not allow this. It may have changed meanwhile.');
    });
  });

  describe('copy as curl', () => {
    it('copies at once when there is no secret', async () => {
      await open();
      await type('[data-url]', 'https://api.example.com/');
      await click('Copy as curl');

      expect(dialog()).toBeNull();
      expect(env.clipboard.text).toBe("curl 'https://api.example.com/'");
      expect(env.toast.messages).toContain('Copied as curl.');
    });

    it('leaves the secret values out unless the user includes them', async () => {
      await open();
      await type('[data-url]', 'https://api.example.com/');
      await tab('Auth');
      await choose('[data-auth-type]', 'bearer');
      await type('[data-token]', TOKEN);
      await click('Copy as curl');

      expect(words(dialog())).toContain('Authorization (bearer)');
      expect(dialog()!.querySelector('[data-curl]')!.textContent).not.toContain(TOKEN);
      await click('Copy', dialog()!);
      expect(env.clipboard.text).toContain(`Bearer ${SECRET_PLACEHOLDER}`);
      expect(env.clipboard.text).not.toContain(TOKEN);
      expect(env.toast.messages).toContain('Copied as curl without the secret values.');

      await click('Copy as curl');
      dialog()!.querySelector<HTMLInputElement>('[data-include-secrets] input')!.click();
      await stable();
      expect(dialog()!.querySelector('[data-curl]')!.textContent).not.toContain(TOKEN);
      await click('Copy', dialog()!);
      expect(env.clipboard.text).toContain(`Bearer ${TOKEN}`);

      await click('Copy as curl');
      env.clipboard.text = '';
      await click('Cancel', dialog()!);
      expect(env.clipboard.text).toBe('');
    });

    it('says when the browser does not allow copying', async () => {
      await open();
      env.clipboard.allowed = false;
      await type('[data-url]', 'https://api.example.com/');
      await click('Copy as curl');

      expect(env.toast.messages).toContain('The browser did not allow copying.');
    });
  });

  describe('create monitor', () => {
    it('confirms what will be converted, creates it, and names what the server did not convert', async () => {
      await open();
      await choose('[data-method]', 'POST');
      await type('[data-url]', 'https://api.example.com/health');
      await tab('Auth');
      await choose('[data-auth-type]', 'bearer');
      await type('[data-token]', TOKEN);
      await click('Create monitor');

      expect([...dialog()!.querySelectorAll('[data-converted] li')].map((li) => words(li))).toEqual([
        'POST https://api.example.com/health',
        'Authorization from Auth (secret, stored encrypted)',
      ]);
      expect(words(dialog())).toContain('Redirects, timings and the answer are not part of a monitor.');
      expect(dialog()!.querySelector<HTMLInputElement>('[data-monitor-name]')!.value).toBe('api.example.com/health');
      await type('[data-monitor-name]', 'Health', dialog()!);
      await choose('[data-interval]', '600', dialog()!);
      await click('Create monitor', dialog()!);

      const create = http.expectOne((r) => r.url === `${REQUESTS}/monitor` && r.method === 'POST');
      expect(create.request.body).toEqual({
        name: 'Health',
        intervalSeconds: 600,
        request: {
          method: 'POST',
          url: 'https://api.example.com/health',
          query: [],
          headers: [],
          body: { type: 'none' },
          auth: { type: 'bearer', token: TOKEN },
        },
      });
      create.flush(
        { monitor: monitor({ id: '00000000-0000-0000-0000-000000000042', name: 'Health' }), notConverted: [{ part: 'body', reason: 'Monitors send a body only with POST.' }] },
        { status: 201, statusText: 'Created' },
      );
      await stable();

      const created = element().querySelector('[data-created]')!;
      expect(words(created)).toContain('Monitor Health was created.');
      expect(words(created)).toContain('Not converted: body: Monitors send a body only with POST.');
      expect(created.querySelector('a')!.getAttribute('href')).toBe('/o/acme/monitors/00000000-0000-0000-0000-000000000042');
    });

    it('lists the values that the history did not store before anything is created', async () => {
      await open('Member', [item()]);
      await click('Load GET https://api.example.com/items');
      http.expectOne(`${REQUESTS}/history/r-1`).flush(stored({ headers: [{ name: 'Authorization', value: null, valueStored: false }] }));
      await stable();
      await click('Create monitor');

      expect([...dialog()!.querySelectorAll('[data-not-converted] li')].map((li) => words(li))).toEqual([
        'header:Authorization The value was not stored in the history. Enter it again, or add it to the monitor.',
      ]);
      await click('Create monitor', dialog()!);
      const create = http.expectOne(`${REQUESTS}/monitor`);
      expect(create.request.body.request.headers).toEqual([]);
      create.flush({ monitor: monitor({ id: '00000000-0000-0000-0000-000000000042' }), notConverted: [] }, { status: 201, statusText: 'Created' });
      await stable();

      expect(words(element().querySelector('[data-created]'))).toContain(
        'Not converted: header:Authorization: The value was not stored in the history. Enter it again, or add it to the monitor.',
      );
    });

    it('cannot convert a PUT and says why', async () => {
      await open();
      await choose('[data-method]', 'PUT');
      await type('[data-url]', 'https://api.example.com/');
      await click('Create monitor');

      expect(words(dialog())).toContain('Monitors use GET, HEAD or POST; a PUT request cannot become a monitor.');
      expect(find('Create monitor', dialog()!)!.disabled).toBe(true);
    });

    it('creates nothing when the dialog is cancelled, and shows a refusal of the plan', async () => {
      await open();
      await type('[data-url]', 'https://api.example.com/');
      await click('Create monitor');
      await click('Cancel', dialog()!);
      http.expectNone(`${REQUESTS}/monitor`);

      await click('Create monitor');
      await click('Create monitor', dialog()!);
      http.expectOne(`${REQUESTS}/monitor`).flush(problem('plan_limit_reached'), { status: 403, statusText: 'Forbidden' });
      await stable();

      expect(words(element().querySelector('[data-field-errors]'))).toContain('Your plan does not allow more. plan_limit_reached');
      expect(element().querySelector('[data-created]')).toBeNull();
    });
  });
});
