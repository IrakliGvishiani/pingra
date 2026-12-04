import { HttpTestingController } from '@angular/common/http/testing';
import { Component } from '@angular/core';
import { TestBed } from '@angular/core/testing';
import { Router, provideRouter, withComponentInputBinding } from '@angular/router';
import { RouterTestingHarness } from '@angular/router/testing';
import { Boundaries, accessToken, channel, monitor, monitorList, organization, page, problem, session, settle, words } from '../../../testing/fakes';
import { Role } from '../../core/api/models';
import { AuthService } from '../../core/auth/auth.service';
import { CurrentOrganization } from '../../core/organizations/current-organization';
import { ConfirmService, Confirmation } from '../../core/ui/confirm-dialog';
import { OverviewPage } from '../organization/overview-page';
import { MONITOR_ROUTES } from './monitors.routes';

@Component({ template: 'fell through' })
class Other {}

const ORG = '/api/v1/organizations/id-acme';
const MONITORS = `${ORG}/monitors`;
const ID = '019ad0a8-0000-7000-8000-000000000001';
const ONE = `${MONITORS}/${ID}`;
const SECRET = { name: 'Authorization', isSecret: true, hasValue: true, value: null };
const FORBIDDEN = { status: 403, statusText: 'x' };
const NOT_FOUND = { status: 404, statusText: 'x' };
const BAD = { status: 400, statusText: 'x' };
const ROLES: Role[] = ['Owner', 'Admin', 'Member', 'Viewer'];

describe('Monitor pages', () => {
  let env: Boundaries;
  let http: HttpTestingController;
  let harness: RouterTestingHarness;
  let asked: Confirmation[];
  let confirmed: boolean;

  async function open(path: string, role: Role = 'Owner'): Promise<void> {
    env = new Boundaries();
    asked = [];
    confirmed = true;
    TestBed.configureTestingModule({
      providers: [
        ...env.providers(),
        provideRouter(
          [
            { path: 'o/:slug/overview', component: OverviewPage },
            { path: 'o/:slug/monitors', children: MONITOR_ROUTES },
            { path: '**', component: Other },
          ],
          withComponentInputBinding(),
        ),
        { provide: ConfirmService, useValue: { ask: async (c: Confirmation) => (asked.push(c), confirmed) } },
      ],
    });
    http = TestBed.inject(HttpTestingController);
    TestBed.inject(AuthService).login('x', 'x').subscribe();
    http.expectOne('/api/v1/auth/login').flush(session(accessToken()));
    const selecting = TestBed.inject(CurrentOrganization).select('id-acme');
    http.expectOne(ORG).flush(organization(role));
    await selecting;
    harness = await RouterTestingHarness.create();
    await harness.navigateByUrl(path);
    await stable();
  }

  async function stable(): Promise<void> {
    await settle();
    await harness.fixture.whenStable();
  }

  const element = () => harness.fixture.nativeElement as HTMLElement;
  const text = () => element().textContent!.replace(/\s+/g, ' ');
  const url = () => TestBed.inject(Router).url;
  const find = (label: string) =>
    [...element().querySelectorAll<HTMLElement>('button, a')].find(
      (b) => b.getAttribute('aria-label') === label || b.textContent!.trim() === label,
    );
  const click = async (label: string) => {
    find(label)!.click();
    await stable();
  };
  const field = (name: string) => element().querySelector<HTMLInputElement>(`[formcontrolname=${name}]`)!;
  const type = async (name: string, value: string) => {
    field(name).value = value;
    field(name).dispatchEvent(new Event('input'));
    await stable();
  };
  const submit = async () => {
    element().querySelector('form')!.dispatchEvent(new Event('submit', { cancelable: true }));
    await stable();
  };
  const options = async (control: string) => {
    element().querySelector<HTMLElement>(`mat-select[formcontrolname=${control}]`)!.click();
    await stable();
    return [...document.querySelectorAll<HTMLElement>('mat-option')];
  };
  const listRequest = () => http.expectOne((r) => r.url === MONITORS && r.method === 'GET');
  const answerList = async (...args: Parameters<typeof monitorList>) => {
    listRequest().flush(monitorList(...args));
    await stable();
  };
  const answerOne = async (changes = {}) => {
    http.expectOne((r) => r.url === ONE && r.method === 'GET').flush(monitor({ id: ID, ...changes }));
    await stable();
  };

  describe('routes', () => {
    for (const path of ['not-a-uuid', '123', `${ID}x`, `${ID}/other`, `${ID}/edit/more`, 'not-a-uuid/edit']) {
      it(`lets ${path} fall through`, async () => {
        await open(`/o/acme/monitors/${path}`);
        expect(text()).toContain('fell through');
      });
    }
  });

  describe('list', () => {
    it('has loading, error with retry, and empty states', async () => {
      await open('/o/acme/monitors');
      expect(element().querySelector('mat-spinner')).not.toBeNull();
      listRequest().flush(problem('internal_error'), { status: 500, statusText: 'x' });
      await stable();
      expect(text()).toContain('Something went wrong on our side');
      await click('Try again');
      await answerList([]);
      expect(text()).toContain('There are no monitors yet.');
      expect(text()).toContain('0 of 5 monitors');
    });

    it('shows what the API sent', async () => {
      await open('/o/acme/monitors');
      const long = `https://example.com/${'a'.repeat(300)}`;
      await answerList([monitor({ id: ID, name: 'API', url: long, state: 'Down', isPaused: true })]);
      expect(text()).toContain('1 of 5 monitors');
      expect(element().querySelector('.url')!.getAttribute('title')).toBe(long);
      expect([...element().querySelectorAll('.tag')].map((t) => t.textContent)).toEqual(['Down', 'Paused']);
      expect(text()).toContain('Every 5 minutes');
      expect(text()).toContain('never');
    });

    it('marks a monitor whose secrets cannot be read', async () => {
      await open('/o/acme/monitors', 'Viewer');
      await answerList([monitor({ id: ID, needsSecretReentry: true }), monitor({ id: 'other', name: 'Other' })]);
      const tags = [...element().querySelectorAll('.tag')].map((t) => t.textContent);
      expect(tags).toEqual(['Unknown', 'Secrets unreadable', 'Unknown']);
      expect(element().querySelector('.tag[title]')!.getAttribute('title')).toContain('Re-enter the secret headers.');
    });

    it('shows the last response time and error', async () => {
      await open('/o/acme/monitors');
      await answerList([
        monitor({ id: ID, lastCheckedAt: '2026-11-29T12:00:00Z', lastResponseMs: 123, lastErrorType: 'TooSlow', state: 'Up' }),
      ]);
      expect(text()).toContain('123 ms');
      expect(text()).toContain('TooSlow');
      expect(text()).not.toContain('never');
    });

    it('shows names and addresses as text', async () => {
      await open('/o/acme/monitors');
      await answerList([monitor({ name: '<img src=x onerror=alert(1)>' })]);
      expect(element().querySelector('img')).toBeNull();
      expect(text()).toContain('<img src=x');
    });

    for (const role of ROLES) {
      it(`offers a ${role} only what the role can do`, async () => {
        await open('/o/acme/monitors', role);
        await answerList([monitor({ id: ID, name: 'API' })]);
        for (const label of ['New monitor', 'Pause API', 'Edit API', 'Delete API']) {
          expect(find(label) !== undefined, label).toBe(role !== 'Viewer');
        }
      });
    }

    it('takes the filters and the page from the address', async () => {
      await open('/o/acme/monitors?state=Down&paused=true&search=api&page=2');
      const { params } = listRequest().request;
      expect(params.keys().map((k) => `${k}=${params.get(k)}`).sort()).toEqual([
        'isPaused=true', 'page=2', 'pageSize=20', 'search=api', 'state=Down',
      ]);
      expect(element().querySelector<HTMLInputElement>('input[type=search]')!.value).toBe('api');
    });

    it('ignores nonsense in the address', async () => {
      await open('/o/acme/monitors?state=down&paused=maybe&page=-1');
      const { params } = listRequest().request;
      expect(params.keys().sort()).toEqual(['page', 'pageSize']);
      expect(params.get('page')).toBe('1');
    });

    it('writes filters to the address, starting at the first page', async () => {
      await open('/o/acme/monitors?page=2&state=Up');
      await answerList([monitor()], 30);
      element().querySelector<HTMLInputElement>('input[type=search]')!.value = ' api ';
      await submit();
      expect(url()).toBe('/o/acme/monitors?state=Up&search=api');
      await answerList([]);
      expect(text()).toContain('No monitor matches these filters.');
    });

    it('writes a chosen state to the address', async () => {
      await open('/o/acme/monitors');
      await answerList([monitor()]);
      element().querySelector<HTMLElement>('mat-select')!.click();
      await stable();
      [...document.querySelectorAll<HTMLElement>('mat-option')].find((o) => o.textContent!.trim() === 'Down')!.click();
      await stable();
      expect(url()).toBe('/o/acme/monitors?state=Down');
    });

    it('pages through', async () => {
      await open('/o/acme/monitors?state=Up');
      await answerList([monitor()], 21);
      expect(text()).toContain('Page 1 of 2');
      await click('Next');
      expect(url()).toBe('/o/acme/monitors?state=Up&page=2');
      expect(listRequest().request.params.get('page')).toBe('2');
    });

    it('goes back when the page does not exist any more', async () => {
      await open('/o/acme/monitors?page=3');
      await answerList([], 20);
      expect(url()).toBe('/o/acme/monitors');
      await answerList([monitor()], 20);
    });

    it('pauses and reloads', async () => {
      await open('/o/acme/monitors');
      await answerList([monitor({ id: ID, name: 'API' })]);
      await click('Pause API');
      http.expectOne({ url: `${ONE}/pause`, method: 'POST' }).flush(monitor({ id: ID, isPaused: true }));
      await stable();
      await answerList([monitor({ id: ID, name: 'API', isPaused: true })]);
      expect(find('Resume API')).toBeDefined();
      expect(env.toast.messages).toEqual(['API is paused.']);
    });

    it('deletes only after the confirmation', async () => {
      await open('/o/acme/monitors');
      await answerList([monitor({ id: ID, name: 'API' })]);
      confirmed = false;
      await click('Delete API');
      http.expectNone(ONE);
      expect(asked[0].title).toBe('Delete API?');

      confirmed = true;
      await click('Delete API');
      http.expectOne({ url: ONE, method: 'DELETE' }).flush(null, { status: 204, statusText: 'x' });
      await stable();
      await answerList([]);
    });

    it('reloads the role after a 403 and hides what is no longer allowed', async () => {
      await open('/o/acme/monitors', 'Member');
      await answerList([monitor({ id: ID, name: 'API' })]);
      await click('Pause API');
      http.expectOne(`${ONE}/pause`).flush(problem('forbidden'), FORBIDDEN);
      await stable();
      http.expectOne(ORG).flush(organization('Viewer'));
      await stable();
      await answerList([monitor({ id: ID, name: 'API' })]);
      expect(find('Pause API')).toBeUndefined();
      expect(find('New monitor')).toBeUndefined();
    });

    it('leaves when the organization is gone', async () => {
      await open('/o/acme/monitors');
      listRequest().flush(problem('not_found'), NOT_FOUND);
      await stable();
      http.expectOne((r) => r.url === '/api/v1/organizations').flush(page());
      await stable();
      expect(url()).toBe('/organizations/gone');
    });
  });

  describe('create', () => {
    it('offers only intervals of the plan, with a hint', async () => {
      await open('/o/acme/monitors/new');
      expect((await options('intervalSeconds')).map((o) => o.textContent!.trim())[0]).toBe('5 minutes');
      expect(text()).toContain('The Free plan allows 5 minutes or longer.');
    });

    it('sends nothing while the form is invalid', async () => {
      await open('/o/acme/monitors/new');
      await submit();
      http.expectNone(MONITORS);
      expect(text()).toContain('This field is required.');
    });

    it('validates the expected status while typing', async () => {
      await open('/o/acme/monitors/new');
      await type('expectedStatus', '200-');
      field('expectedStatus').dispatchEvent(new Event('blur'));
      await stable();
      expect(text()).toContain('This does not have the right format.');
      await type('expectedStatus', '200-204, 301');
      expect(text()).not.toContain('This does not have the right format.');
    });

    it('shows the body only for POST', async () => {
      await open('/o/acme/monitors/new');
      expect(field('body')).toBeNull();
      (await options('method')).find((o) => o.textContent!.trim() === 'POST')!.click();
      await stable();
      expect(field('body')).not.toBeNull();
    });

    it('warns that a body is visible to every member, only where there is one', async () => {
      const notice =
        'The body is stored as plain text and is visible to every member of the organization. Put secrets in a secret header.';
      await open('/o/acme/monitors/new');
      expect(text()).not.toContain(notice);
      (await options('method')).find((o) => o.textContent!.trim() === 'POST')!.click();
      await stable();
      expect(text()).toContain(notice);
      expect(field('body').getAttribute('aria-describedby')).toContain('body-notice');
    });

    it('refuses an expected text for HEAD', async () => {
      await open('/o/acme/monitors/new');
      await type('name', 'API');
      await type('url', 'https://example.com');
      await type('bodyContains', 'ok');
      (await options('method')).find((o) => o.textContent!.trim() === 'HEAD')!.click();
      await stable();
      await submit();
      http.expectNone(MONITORS);
      expect(text()).toContain('Responses to HEAD have no body to search.');
      await type('bodyContains', '');
      await submit();
      expect(http.expectOne(MONITORS).request.body).toMatchObject({ method: 'HEAD', bodyContains: null });
    });

    it('creates a monitor with a secret header and opens it', async () => {
      await open('/o/acme/monitors/new', 'Member');
      await type('name', 'API');
      await type('url', 'https://example.com');
      await click('Add header');
      const row = element().querySelector('app-headers-editor')!;
      const [name, value] = [...row.querySelectorAll<HTMLInputElement>('input[matInput], input.mat-mdc-input-element')];
      name.value = 'X-Token';
      name.dispatchEvent(new Event('input'));
      row.querySelector<HTMLInputElement>('input[type=checkbox]')!.click();
      await stable();
      expect(value.type).toBe('password');
      value.value = 'change_me';
      value.dispatchEvent(new Event('input'));
      await submit();

      const request = http.expectOne({ url: MONITORS, method: 'POST' });
      expect(request.request.body).toMatchObject({
        name: 'API', url: 'https://example.com', headers: [{ name: 'X-Token', value: 'change_me', isSecret: true }],
      });
      request.flush(monitor({ id: ID }));
      await stable();
      expect(url()).toBe(`/o/acme/monitors/${ID}`);
    });

    it('explains a reached limit with the usage and keeps the form', async () => {
      await open('/o/acme/monitors/new');
      await type('name', 'API');
      await type('url', 'https://example.com');
      await submit();
      http.expectOne(MONITORS).flush({ ...problem('plan_limit_reached'), limit: 5, usage: 5 }, FORBIDDEN);
      await stable();
      expect(text()).toContain('Your plan allows 5 and 5 are in use.');
      expect(field('name').value).toBe('API');
      http.expectNone(ORG);
    });

    it('shows field errors of the server on the fields', async () => {
      await open('/o/acme/monitors/new');
      await type('name', 'API');
      await type('url', 'https://u:p@example.com');
      await submit();
      http
        .expectOne(MONITORS)
        .flush(problem('validation_failed', { url: [{ code: 'credentials_not_allowed', message: 'x' }] }), BAD);
      await stable();
      expect(text()).toContain('Remove the user name and password');
      expect(text()).not.toContain('Server text');
    });

    it('reloads the role after a 403', async () => {
      await open('/o/acme/monitors/new', 'Member');
      await type('name', 'API');
      await type('url', 'https://example.com');
      await submit();
      http.expectOne(MONITORS).flush(problem('forbidden'), FORBIDDEN);
      await stable();
      http.expectOne(ORG).flush(organization('Viewer'));
      await stable();
      expect(element().querySelector('form')).toBeNull();
      expect(text()).toContain('Your role does not allow');
    });

    it('offers nothing to a Viewer', async () => {
      await open('/o/acme/monitors/new', 'Viewer');
      expect(element().querySelector('form')).toBeNull();
    });
  });

  describe('edit', () => {
    it('masks stored secrets and keeps them', async () => {
      await open(`/o/acme/monitors/${ID}/edit`);
      await answerOne({ headers: [SECRET] });
      expect(text()).toContain('leave empty to keep');
      expect(field('value').type).toBe('password');
      expect(field('value').value).toBe('');

      await type('name', 'Renamed');
      await submit();
      const request = http.expectOne({ url: ONE, method: 'PATCH' });
      expect(request.request.body).toEqual({ name: 'Renamed' });
      request.flush(monitor({ id: ID, name: 'Renamed' }));
      await stable();
      expect(url()).toBe(`/o/acme/monitors/${ID}`);
      expect(env.toast.messages).toEqual(['Renamed was saved.']);
    });

    it('withdraws the hint when the stored value cannot be kept', async () => {
      await open(`/o/acme/monitors/${ID}/edit`);
      await answerOne({ headers: [SECRET] });
      element().querySelector<HTMLInputElement>('input[type=checkbox]')!.click();
      await stable();
      expect(text()).not.toContain('leave empty to keep');
      await submit();
      http.expectNone(ONE);
    });

    it('explains that a new server needs the secret again, and sends it', async () => {
      await open(`/o/acme/monitors/${ID}/edit`);
      await answerOne({ headers: [SECRET] });
      await type('url', 'https://example.org/');
      expect(text()).toContain('The address leads to another server. Enter the value again.');
      expect(text()).not.toContain('leave empty to keep');
      await submit();
      http.expectNone((r) => r.method === 'PATCH');

      await type('value', 'change_me');
      await submit();
      expect(http.expectOne({ url: ONE, method: 'PATCH' }).request.body).toEqual({
        url: 'https://example.org/', headers: [{ name: 'Authorization', value: 'change_me', isSecret: true }],
      });
    });

    it('sends nothing when nothing changed', async () => {
      await open(`/o/acme/monitors/${ID}/edit`);
      await answerOne();
      await submit();
      http.expectNone((r) => r.method === 'PATCH');
      expect(url()).toBe(`/o/acme/monitors/${ID}`);
    });

    it('can clear optional values', async () => {
      await open(`/o/acme/monitors/${ID}/edit`);
      await answerOne({ maxResponseMs: 500, bodyContains: 'ok' });
      await type('maxResponseMs', '');
      await type('bodyContains', '');
      await submit();
      expect(http.expectOne({ url: ONE, method: 'PATCH' }).request.body).toEqual({ maxResponseMs: null, bodyContains: null });
    });

    it('asks for nothing as a Viewer', async () => {
      await open(`/o/acme/monitors/${ID}/edit`, 'Viewer');
      http.expectNone(ONE);
      expect(element().querySelector('form')).toBeNull();
    });
  });

  describe('detail', () => {
    for (const role of ROLES) {
      it(`shows a ${role} the settings and the matching actions`, async () => {
        await open(`/o/acme/monitors/${ID}`, role);
        await answerOne({ headers: [SECRET, { name: 'Accept', isSecret: false, hasValue: true, value: 'text/plain' }] });
        expect(text()).toContain('200-299');
        expect(text()).toContain('••••••');
        expect(text()).toContain('text/plain');
        for (const label of ['Edit', 'Pause', 'Delete']) {
          expect(find(label) !== undefined, label).toBe(role !== 'Viewer');
        }
      });
    }

    it('explains that the monitor is gone', async () => {
      await open(`/o/acme/monitors/${ID}`);
      http.expectOne(ONE).flush(problem('monitor_not_found'), NOT_FOUND);
      await stable();
      expect(text()).toContain('This monitor does not exist any more.');
      expect(TestBed.inject(CurrentOrganization).organization()).not.toBeNull();
    });

    it('resumes', async () => {
      await open(`/o/acme/monitors/${ID}`);
      await answerOne({ isPaused: true });
      await click('Resume');
      http.expectOne({ url: `${ONE}/resume`, method: 'POST' }).flush(monitor({ id: ID }));
      await stable();
      await answerOne();
      expect(find('Pause')).toBeDefined();
    });

    it('deletes after the confirmation and returns to the list', async () => {
      await open(`/o/acme/monitors/${ID}`);
      await answerOne();
      await click('Delete');
      http.expectOne({ url: ONE, method: 'DELETE' }).flush(null, { status: 204, statusText: 'x' });
      await stable();
      expect(url()).toBe('/o/acme/monitors');
    });
  });

  describe('notify section', () => {
    it('belongs to the editing of a monitor', async () => {
      await open(`/o/acme/monitors/${ID}/edit`, 'Member');
      await answerOne();
      http.expectOne((r) => r.url === `${ORG}/channels`).flush(page({ ...channel(), name: 'Hook' }));
      http.expectOne(`${ONE}/channels`).flush({ channelIds: [] });
      await stable();
      expect(text()).toContain('Notify');
      expect(text()).toContain('Hook');
    });

    it('is announced for a new monitor', async () => {
      await open('/o/acme/monitors/new');
      expect(text()).toContain('You can choose who is told about this monitor after it was created.');
      http.expectNone((r) => r.url === `${ORG}/channels`);
    });

    it('is not for a Viewer', async () => {
      await open(`/o/acme/monitors/${ID}/edit`, 'Viewer');
      http.expectNone((r) => r.url === `${ORG}/channels`);
      expect(text()).not.toContain('Notify');
    });
  });

  describe('overview', () => {
    it('shows real counts and the usage of the plan', async () => {
      await open('/o/acme/overview');
      const list = { ...monitorList([]), summary: { limit: 5, total: 4, paused: 1, unknown: 2, up: 1, down: 1, needsSecretReentry: 0 } };
      listRequest().flush(list);
      await stable();
      const cards = [...element().querySelectorAll('mat-card')].map((c) => c.textContent!.trim().replace(/\s+/g, ' '));
      expect(cards).toEqual(['Monitors4', 'Up1', 'Down1', 'Unknown2', 'Paused1', 'Open incidents–']);
      expect(text()).toContain('4 of 5 monitors used.');
    });

    it('can retry', async () => {
      await open('/o/acme/overview');
      listRequest().flush(problem('internal_error'), { status: 500, statusText: 'x' });
      await stable();
      await click('Try again');
      await answerList([monitor()]);
      expect(text()).toContain('1 of 5 monitors used.');
    });

    const SECOND = '019ad0a8-0000-7000-8000-000000000002';
    const summary = (uptimePercent: number | null, checks = 10) => ({ checks, failures: 0, uptimePercent, averageMs: null, p50Ms: null, p95Ms: null, p99Ms: null });
    const organizationChart = (monitors: unknown[], uptimePercent: number | null = 99.95) => ({
      from: 'x', to: 'x', resolution: 'Hour', summary: summary(uptimePercent, 30), monitors, incidents: 1,
    });
    const summaryRequests = () => http.match((r) => r.url === `${ORG}/chart-summary`);
    const uptime = () => element().querySelector('[aria-labelledby=uptime]')!;

    it('shows the uptime of all monitors and of each one for the selected range', async () => {
      await open('/o/acme/overview');
      const requests = summaryRequests();
      expect(requests.map((r) => r.request.params.get('range'))).toEqual(['24h']);
      requests[0].flush(organizationChart([
        { id: ID, name: 'API', checks: 20, uptimePercent: 99.95 },
        { id: SECOND, name: 'Beta', checks: 0, uptimePercent: null },
      ]));
      await stable();
      expect(words(uptime().querySelector('app-figure-list'))).toBe('All monitors 99.95 % Checks 30 Incidents 1');
      const rows = [...uptime().querySelectorAll('tbody tr')].map((r) => words(r));
      expect(rows).toEqual(['API 20 99.95 %', 'Beta 0 no data']);
      expect(uptime().querySelector('tbody a')!.getAttribute('href')).toBe(`/o/acme/monitors/${ID}`);
      expect(words(uptime().querySelector('thead'))).toBe('Monitor Checks Uptime');
    });

    it('asks again when another range is picked', async () => {
      await open('/o/acme/overview');
      summaryRequests().forEach((r) => r.flush(organizationChart([])));
      await stable();
      await click('7 days');
      const requests = summaryRequests();
      expect(requests.map((r) => r.request.params.get('range'))).toEqual(['7d']);
      requests[0].flush(organizationChart([{ id: ID, name: 'API', checks: 5, uptimePercent: 80 }], 80));
      await stable();
      expect(find('7 days')!.getAttribute('aria-pressed')).toBe('true');
      expect(find('24 hours')!.getAttribute('aria-pressed')).toBe('false');
      expect([...uptime().querySelectorAll('tbody tr')].map((r) => words(r))).toEqual(['API 5 80 %']);
    });

    it('says no data instead of 100 % when nothing was checked, and lets a failed load be retried', async () => {
      await open('/o/acme/overview');
      listRequest().flush(monitorList([]));
      summaryRequests()[0].flush(problem('internal_error'), { status: 500, statusText: 'x' });
      await stable();
      expect(uptime().querySelector('[role=alert]')).not.toBeNull();
      (uptime().querySelector('[role=alert] button') as HTMLButtonElement).click();
      await stable();
      summaryRequests()[0].flush(organizationChart([], null));
      await stable();
      expect(words(uptime().querySelector('app-figure-list'))).toContain('All monitors no data');
      expect(words(uptime())).not.toContain('100 %');
    });
  });
});
