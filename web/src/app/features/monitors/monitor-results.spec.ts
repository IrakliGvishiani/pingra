import { HttpTestingController, TestRequest } from '@angular/common/http/testing';
import { Component } from '@angular/core';
import { TestBed } from '@angular/core/testing';
import { Router, provideRouter, withComponentInputBinding } from '@angular/router';
import { RouterTestingHarness } from '@angular/router/testing';
import {
  Boundaries, accessToken, checkResult, incident, monitor, organization, page, problem, session, settle, stats, words,
} from '../../../testing/fakes';
import { CheckResultDto, Role } from '../../core/api/models';
import { AuthService } from '../../core/auth/auth.service';
import { CurrentOrganization } from '../../core/organizations/current-organization';
import { MONITOR_ROUTES } from './monitors.routes';

@Component({ template: 'gone' })
class Gone {}

const ORG = '/api/v1/organizations/id-acme';
const ID = '019ad0a8-0000-7000-8000-000000000001';
const ONE = `${ORG}/monitors/${ID}`;
const CONFLICT = { status: 409, statusText: 'x' };

describe('Monitor detail with results', () => {
  let env: Boundaries;
  let http: HttpTestingController;
  let harness: RouterTestingHarness;

  async function open(role: Role = 'Owner'): Promise<void> {
    env = new Boundaries();
    TestBed.configureTestingModule({
      providers: [
        ...env.providers(),
        provideRouter(
          [
            { path: 'o/:slug/monitors', children: MONITOR_ROUTES },
            { path: 'organizations/gone', component: Gone },
          ],
          withComponentInputBinding(),
        ),
      ],
    });
    http = TestBed.inject(HttpTestingController);
    TestBed.inject(AuthService).login('x', 'x').subscribe();
    http.expectOne('/api/v1/auth/login').flush(session(accessToken()));
    const selecting = TestBed.inject(CurrentOrganization).select('id-acme');
    http.expectOne(ORG).flush(organization(role));
    await selecting;
    harness = await RouterTestingHarness.create();
    await harness.navigateByUrl(`/o/acme/monitors/${ID}`);
    await stable();
  }

  async function stable(): Promise<void> {
    await settle();
    await harness.fixture.whenStable();
    await settle();
  }

  const element = () => harness.fixture.nativeElement as HTMLElement;
  const text = () => element().textContent!.replace(/\s+/g, ' ');
  const find = (label: string) => [...element().querySelectorAll<HTMLButtonElement>('button')].find((b) => b.textContent!.trim() === label);
  const click = async (label: string) => {
    find(label)!.click();
    await stable();
  };
  const pending = (part: string): TestRequest[] => http.match((r) => r.url === `${ONE}${part}`);

  async function answer(results: readonly CheckResultDto[] = [], options: { total?: number; monitor?: object; stats?: object; incidents?: unknown[] } = {}) {
    pending('').forEach((r) => r.flush(monitor({ id: ID, ...options.monitor })));
    await stable();
    pending('/results').forEach((r) => {
      const size = Number(r.request.params.get('pageSize'));
      r.flush({ items: results.slice(0, size), page: 1, pageSize: size, totalCount: options.total ?? results.length });
    });
    pending('/stats').forEach((r) => r.flush(stats({ range: r.request.params.get('range')!, ...options.stats })));
    http.match((r) => r.url === `${ORG}/incidents`).forEach((r) => r.flush(page(...(options.incidents ?? []))));
    await stable();
  }

  const RESULTS = [
    checkResult({ id: 3, checkedAt: '2026-11-29T12:02:00Z', success: false, statusCode: 503, responseMs: 40, errorType: 'UnexpectedStatus', errorMessage: 'Status 503, expected 200-299.' }),
    checkResult({ id: 2, checkedAt: '2026-11-29T12:01:00Z', success: false, statusCode: null, responseMs: null, errorType: 'Timeout' }),
    checkResult({ id: 1, checkedAt: '2026-11-29T12:00:00Z', responseMs: 20 }),
  ];

  it('asks for the chart, the first page of the table and both statistics', async () => {
    await open();
    http.expectOne(ONE).flush(monitor({ id: ID }));
    await stable();
    expect(pending('/results').map((r) => `${r.request.params.get('page')}/${r.request.params.get('pageSize')}`).sort()).toEqual(['1/10', '1/100']);
    expect(pending('/stats').map((r) => r.request.params.get('range')).sort()).toEqual(['1h', '24h']);
  });

  it('shows the results as a table with local time and UTC as tooltip', async () => {
    await open();
    await answer(RESULTS);
    const rows = [...element().querySelectorAll('tbody tr')].map((r) => [...r.querySelectorAll('td')].slice(1).map((c) => c.textContent!.trim()));
    expect(rows).toEqual([
      ['Failed', '503', '40 ms', 'UnexpectedStatus'],
      ['Failed', '–', '–', 'Timeout'],
      ['OK', '200', '20 ms', ''],
    ]);
    const time = element().querySelector('tbody time')!;
    expect(time.getAttribute('title')).toBe('2026-11-29 12:02:00 UTC');
    expect(time.getAttribute('datetime')).toBe('2026-11-29T12:02:00Z');
  });

  it('draws the chart from the oldest to the newest with marked failures and a description', async () => {
    await open();
    await answer(RESULTS);
    expect(env.chart.loads).toBe(1);
    expect(env.chart.points.map((p) => [p.value, p.failed])).toEqual([[20, false], [null, true], [40, true]]);
    expect(element().querySelector('canvas')!.getAttribute('aria-label')).toBe(
      'Response times of the last 3 checks: 20 to 40 ms, 2 failed. The table below has the same data.',
    );
  });

  it('does not load the chart library without results', async () => {
    await open();
    await answer([]);
    expect(text()).toContain('There are no results yet.');
    expect(env.chart.loads).toBe(0);
  });

  it('keeps working when the chart library does not load', async () => {
    await open();
    env.chart.fails = true;
    await answer(RESULTS);
    expect(element().querySelectorAll('tbody tr').length).toBe(3);
    expect(element().querySelector('canvas')!.getAttribute('aria-label')).toContain('3 checks');
  });

  it('destroys the chart with the page', async () => {
    await open();
    await answer(RESULTS);
    await harness.navigateByUrl('/o/acme/monitors');
    await settle();
    expect(env.chart.destroyed).toBe(1);
  });

  it('shows the last hour in full, and from the last 24 hours only what the history does not show', async () => {
    await open();
    await answer(RESULTS, { stats: { total: 12, failures: 2, uptimePercent: 83.33, averageMs: 30.5, minMs: 20, maxMs: 40, p95Ms: 40 } });
    const cards = [...element().querySelectorAll('app-stats-cards')].map((c) => words(c));
    expect(cards[0]).toBe('Last hour Uptime 83.33 % Checks 12 Failed 2 Average 30.5 ms Fastest 20 ms Slowest 40 ms p95 n/a');
    // Uptime, checks, failures, average and p95 of 24 hours are in the history panel; the extremes are not.
    expect(cards[1]).toBe('Last 24 hours Fastest 20 ms Slowest 40 ms');
  });

  for (const [total, expected] of [[0, 'n/a'], [1, 'n/a'], [19, 'n/a'], [20, '40 ms'], [500, '40 ms']] as const) {
    it(`shows p95 as ${expected} with ${total} results, and explains it`, async () => {
      await open();
      await answer(RESULTS, { stats: { total, p95Ms: total === 0 ? null : 40 } });
      const item = [...element().querySelectorAll('app-stats-cards')[0].querySelectorAll('dl > div')].find(
        (d) => d.querySelector('dt')!.textContent!.trim() === 'p95',
      )!;
      expect(item.querySelector('dd')!.textContent!.trim()).toBe(expected);
      expect(item.querySelector('dt')!.getAttribute('title')).toBe('95% of checks were faster than this');
      expect(text()).not.toContain('95 %');
    });
  }

  it('shows dashes when there is nothing to calculate or the statistics fail', async () => {
    await open();
    http.expectOne(ONE).flush(monitor({ id: ID }));
    await stable();
    const [hour, day] = pending('/stats');
    hour.flush(stats({ total: 0 }));
    day.flush(problem('internal_error'), { status: 500, statusText: 'x' });
    pending('/results').forEach((r) => r.flush({ items: [], page: 1, pageSize: 10, totalCount: 0 }));
    await stable();
    const cards = [...element().querySelectorAll('app-stats-cards')].map((c) => c.textContent!.replace(/\s+/g, ' '));
    expect(cards[0]).toContain('Uptime–');
    expect(cards[1]).toContain('Fastest–');
    expect(cards[1]).not.toContain('Uptime');
    expect(text()).not.toContain('went wrong');
  });

  it('pages through the results', async () => {
    await open();
    await answer(RESULTS, { total: 25 });
    expect(text()).toContain('Page 1 of 3');
    await click('Older');
    const [request] = pending('/results');
    expect(request.request.params.get('page')).toBe('2');
    request.flush({ items: [checkResult({ id: 99 })], page: 2, pageSize: 10, totalCount: 25 });
    await stable();
    expect(text()).toContain('Page 2 of 3');
    expect(element().querySelectorAll('tbody tr').length).toBe(1);
  });

  for (const [last, expected] of [
    [{ lastCheckedAt: null }, 'Last checked never'],
    [{ lastCheckedAt: '2026-11-29T12:00:00Z', lastStatusCode: 200, lastResponseMs: 12, lastErrorType: null }, '200 in 12 ms'],
    [{ lastCheckedAt: '2026-11-29T12:00:00Z', lastStatusCode: 503, lastResponseMs: 12, lastErrorType: 'UnexpectedStatus' }, 'UnexpectedStatus, 503 in 12 ms'],
    [{ lastCheckedAt: '2026-11-29T12:00:00Z', lastStatusCode: null, lastResponseMs: null, lastErrorType: 'Timeout' }, 'Timeout'],
  ] as const) {
    it(`summarizes the last check: ${expected}`, async () => {
      await open();
      await answer([], { monitor: last });
      expect(text()).toContain(expected);
    });
  }

  for (const role of ['Owner', 'Viewer'] as const) {
    it(`explains to a ${role} that the secret settings cannot be read`, async () => {
      await open(role);
      await answer([checkResult({ success: false, statusCode: null, responseMs: null, errorType: 'ConfigurationError' })], {
        monitor: { lastCheckedAt: '2026-11-29T12:00:00Z', lastErrorType: 'ConfigurationError', state: 'Up' },
      });
      const alert = element().querySelector('[role=alert]')!;
      expect(alert.textContent!.trim()).toBe("Pingra could not read the monitor's secret settings. Re-enter the secret headers.");
      expect(element().querySelector('app-monitor-badges')!.textContent).toContain('Up');
      expect(element().querySelector('tbody')!.textContent).toContain('Failed');
    });
  }

  it('explains nothing special about other errors', async () => {
    await open();
    await answer([], { monitor: { lastCheckedAt: '2026-11-29T12:00:00Z', lastErrorType: 'Timeout' } });
    expect(element().querySelector('[role=alert]')).toBeNull();
  });

  it('withdraws the explanation after the next successful check', async () => {
    await open();
    await answer([], { monitor: { lastCheckedAt: '2026-11-29T12:00:00Z', lastErrorType: 'ConfigurationError' } });
    expect(element().querySelector('[role=alert]')).not.toBeNull();
    env.clock.advance(15_000);
    await settle();
    await answer([], { monitor: { lastCheckedAt: '2026-11-29T12:01:00Z', lastStatusCode: 200, lastResponseMs: 5 } });
    expect(element().querySelector('[role=alert]')).toBeNull();
  });

  describe('incidents', () => {
    it('shows a banner with a link while the monitor is down', async () => {
      await open('Viewer');
      await answer(RESULTS, { monitor: { state: 'Down', openIncidentId: 'i-1' } });
      const banner = element().querySelector('[role=alert]')!;
      expect(words(banner)).toBe('This monitor is down. Show the incident');
      expect(banner.querySelector('a')!.getAttribute('href')).toBe('/o/acme/incidents/i-1');
    });

    it('has no banner without one, also when checks fail', async () => {
      await open();
      await answer(RESULTS, { monitor: { state: 'Up', lastErrorType: 'Timeout' } });
      expect(element().querySelector('[role=alert]')).toBeNull();
      expect(text()).toContain('There were no incidents.');
    });

    it('lists the last ones of this monitor', async () => {
      await open();
      http.expectOne(ONE).flush(monitor({ id: ID }));
      await stable();
      const request = http.expectOne((r) => r.url === `${ORG}/incidents`);
      expect([request.request.params.get('monitorId'), request.request.params.get('pageSize')]).toEqual([ID, '5']);
      request.flush(page(incident({ cause: 'Dns' })));
      await stable();
      expect(text()).toContain('The host name could not be resolved');
    });

    it('takes the banner away when the monitor recovers', async () => {
      await open();
      await answer(RESULTS, { monitor: { state: 'Down', openIncidentId: 'i-1' } });
      env.clock.advance(15_000);
      await settle();
      await answer(RESULTS, { monitor: { state: 'Up' } });
      expect(element().querySelector('[role=alert]')).toBeNull();
    });

    it('keeps the list when it cannot be brought up to date', async () => {
      await open();
      await answer(RESULTS, { incidents: [incident({ cause: 'Dns' })] });
      env.clock.advance(15_000);
      await settle();
      http.expectOne(ONE).flush(monitor({ id: ID }));
      await stable();
      http.expectOne((r) => r.url === `${ORG}/incidents`).flush(null, { status: 500, statusText: 'x' });
      await stable();
      expect(text()).toContain('The host name could not be resolved');
    });

    it('asks for the secrets until a check worked again', async () => {
      await open();
      await answer(RESULTS, { monitor: { needsSecretReentry: true, lastErrorType: 'InternalError' } });
      expect(element().querySelector('[role=alert]')!.textContent).toContain('Re-enter the secret headers.');
      expect(text()).toContain('Secrets unreadable');
    });
  });

  describe('polling', () => {
    it('refreshes every 15 seconds without hiding what is shown', async () => {
      await open();
      await answer(RESULTS);
      env.clock.advance(15_000);
      await settle();
      expect(element().querySelector('app-monitor-results mat-spinner')).toBeNull();
      expect(element().querySelectorAll('tbody tr').length).toBe(3);
      await answer([checkResult({ id: 4 }), ...RESULTS], { monitor: { state: 'Down' } });
      expect(element().querySelectorAll('tbody tr').length).toBe(4);
      expect(element().querySelector('app-monitor-badges')!.textContent).toContain('Down');
      expect(env.chart.loads).toBe(1);
      expect(env.chart.points.length).toBe(4);
    });

    it('keeps what is shown when a refresh fails', async () => {
      await open();
      await answer(RESULTS);
      env.clock.advance(15_000);
      await settle();
      for (const part of ['', '/results', '/stats']) {
        pending(part).forEach((r) => r.flush(problem('internal_error'), { status: 500, statusText: 'x' }));
        await stable();
      }
      pending('/results').forEach((r) => r.flush(problem('internal_error'), { status: 500, statusText: 'x' }));
      pending('/stats').forEach((r) => r.flush(problem('internal_error'), { status: 500, statusText: 'x' }));
      await stable();
      expect(element().querySelectorAll('tbody tr').length).toBe(3);
      expect(text()).not.toContain('went wrong');
      env.clock.advance(15_000);
      await settle();
      expect(pending('').length).toBe(1);
    });

    it('asks for nothing while the tab is hidden and catches up when it is shown again', async () => {
      await open();
      await answer(RESULTS);
      env.visibility.set(false);
      env.clock.advance(120_000);
      await settle();
      expect(pending('').length).toBe(0);
      expect(pending('/results').length).toBe(0);
      env.visibility.set(true);
      await settle();
      expect(pending('').length).toBe(1);
    });

    it('ends with the page', async () => {
      await open();
      await answer(RESULTS);
      await harness.navigateByUrl('/o/acme/monitors');
      await settle();
      env.clock.advance(60_000);
      await settle();
      expect(pending('').length).toBe(0);
      expect(env.visibility.listeners).toBe(0);
    });

    it('stays on the page of the table that is open', async () => {
      await open();
      await answer(RESULTS, { total: 25 });
      await click('Older');
      await answer(RESULTS, { total: 25 });
      env.clock.advance(15_000);
      await settle();
      pending('').forEach((r) => r.flush(monitor({ id: ID })));
      await stable();
      expect(pending('/results').map((r) => r.request.params.get('page')).sort()).toEqual(['1', '2']);
    });

    it('leaves when the organization is gone', async () => {
      await open();
      await answer(RESULTS);
      env.clock.advance(15_000);
      await settle();
      http.expectOne(ONE).flush(problem('not_found'), { status: 404, statusText: 'x' });
      await settle();
      http.expectOne((r) => r.url === '/api/v1/organizations').flush({ items: [], page: 1, pageSize: 100, totalCount: 0 });
      await stable(); // until the navigation has ended, so that nothing is left over after the test
      expect(TestBed.inject(CurrentOrganization).organization()).toBeNull();
      expect(TestBed.inject(Router).url).toBe('/organizations/gone');
    });
  });

  describe('check now', () => {
    for (const role of ['Owner', 'Admin', 'Member', 'Viewer'] as const) {
      it(`is ${role === 'Viewer' ? 'hidden from' : 'offered to'} a ${role}`, async () => {
        await open(role);
        await answer(RESULTS);
        expect(find('Check now') !== undefined).toBe(role !== 'Viewer');
      });
    }

    it('is not offered for a paused monitor', async () => {
      await open();
      await answer([], { monitor: { isPaused: true } });
      expect(find('Check now')).toBeUndefined();
    });

    it('requests a check and refreshes soon', async () => {
      await open();
      await answer(RESULTS);
      await click('Check now');
      http.expectOne({ url: `${ONE}/check-now`, method: 'POST' }).flush(monitor({ id: ID }), { status: 202, statusText: 'x' });
      await stable();
      expect(env.toast.messages).toEqual(['A check was requested.']);
      expect(pending('').length).toBe(0);
      env.clock.advance(2_000);
      await settle();
      expect(pending('').length).toBe(1);
    });

    for (const [code, message] of [
      ['check_now_too_soon', 'Please wait ten seconds between two requested checks.'],
      ['monitor_paused', 'This monitor is paused. Resume it to check it.'],
    ]) {
      it(`explains ${code}`, async () => {
        await open();
        await answer(RESULTS);
        await click('Check now');
        http.expectOne(`${ONE}/check-now`).flush(problem(code), CONFLICT);
        await stable();
        expect(env.toast.messages).toEqual([message]);
        expect(find('Check now')!.disabled).toBe(false);
      });
    }

    it('reloads the role after a 403', async () => {
      await open('Member');
      await answer(RESULTS);
      await click('Check now');
      http.expectOne(`${ONE}/check-now`).flush(problem('forbidden'), { status: 403, statusText: 'x' });
      await stable();
      http.expectOne(ORG).flush(organization('Viewer'));
      await stable();
      expect(find('Check now')).toBeUndefined();
      expect(TestBed.inject(Router).url).toBe(`/o/acme/monitors/${ID}`);
    });
  });
});
