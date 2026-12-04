import { HttpTestingController, TestRequest } from '@angular/common/http/testing';
import { TestBed } from '@angular/core/testing';
import { Meta, Title } from '@angular/platform-browser';
import { provideRouter, withComponentInputBinding } from '@angular/router';
import { RouterTestingHarness } from '@angular/router/testing';
import { Boundaries, accessToken, problem, session, settle, words } from '../../../testing/fakes';
import { PublicDayDto, PublicStatusPageDto } from '../../core/api/models';
import { AuthService } from '../../core/auth/auth.service';
import { PublicStatusPage } from './public-status-page';
import { barLevel, dayLabel } from './uptime-bars';

const URL = '/api/v1/public/status/acme';

function days(count = 90, changes: (index: number) => Partial<PublicDayDto> = () => ({})): PublicDayDto[] {
  const first = Date.UTC(2026, 8, 6);
  return Array.from({ length: count }, (_, i) => ({
    date: new Date(first + i * 86_400_000).toISOString().slice(0, 10),
    checks: 0,
    failures: 0,
    uptimePercent: null,
    ...changes(i),
  }));
}

function statusPage(changes: Partial<PublicStatusPageDto> = {}): PublicStatusPageDto {
  return {
    title: 'Acme status',
    description: 'Our public services',
    noIndex: false,
    state: 'operational',
    generatedAt: '2026-12-04T10:00:00Z',
    monitors: [
      {
        name: 'Billing',
        state: 'operational',
        uptimePercent: 99.67,
        days: days(90, (i) => (i === 89 ? { checks: 200, failures: 1, uptimePercent: 99.5 } : i === 88 ? { checks: 100, failures: 0, uptimePercent: 100 } : {})),
      },
      { name: 'Website', state: 'down', uptimePercent: null, days: days() },
    ],
    incidents: [
      { monitor: 'Website', startedAt: '2026-12-04T09:48:00Z', resolvedAt: null, durationSeconds: 720, ongoing: true },
      { monitor: 'Billing', startedAt: '2026-12-01T08:00:00Z', resolvedAt: '2026-12-01T08:42:00Z', durationSeconds: 2520, ongoing: false },
    ],
    ...changes,
  };
}

describe('Public status page', () => {
  let env: Boundaries;
  let http: HttpTestingController;
  let harness: RouterTestingHarness;

  async function open(signedIn = false): Promise<void> {
    env = new Boundaries();
    TestBed.configureTestingModule({
      providers: [...env.providers(), provideRouter([{ path: 'status/:slug', component: PublicStatusPage }], withComponentInputBinding())],
    });
    http = TestBed.inject(HttpTestingController);
    if (signedIn) {
      TestBed.inject(AuthService).login('x', 'x').subscribe();
      http.expectOne('/api/v1/auth/login').flush(session(accessToken()));
      await settle();
      // The access token has expired: any call through the interceptor would refresh first.
      // Like a laptop that slept: no early refresh ran.
      env.clock.sleep(60 * 60 * 1000);
    }
    harness = await RouterTestingHarness.create();
    await harness.navigateByUrl('/status/acme');
    await stable();
  }

  async function stable(): Promise<void> {
    await settle();
    await harness.fixture.whenStable();
    await settle();
  }

  const element = () => harness.fixture.nativeElement as HTMLElement;
  const text = () => words(element());
  const request = (): TestRequest => http.expectOne(URL);
  const answer = async (body: PublicStatusPageDto = statusPage()) => {
    request().flush(body);
    await stable();
  };

  it('shows a spinner, then the page with its title and description', async () => {
    await open();
    expect(element().querySelector('mat-spinner')).not.toBeNull();
    await answer();
    expect(words(element().querySelector('h1'))).toBe('Acme status');
    expect(text()).toContain('Our public services');
    expect(TestBed.inject(Title).getTitle()).toBe('Acme status');
  });

  for (const [state, banner] of [
    ['operational', 'All systems operational'],
    ['degraded', 'Some systems are degraded'],
    ['down', 'Some systems are down'],
    ['unknown', 'The status is not known right now'],
  ] as const) {
    it(`says "${banner}" for a page that is ${state}`, async () => {
      await open();
      await answer(statusPage({ state }));
      const element_ = element().querySelector('[data-banner]')!;
      expect(words(element_)).toBe(banner);
      expect(element_.getAttribute('role')).toBe('status');
      expect(element_.classList).toContain(state);
    });
  }

  it('lists each monitor with its state, its uptime and 90 daily bars', async () => {
    await open();
    await answer();
    const rows = [...element().querySelectorAll('[data-monitor]')];
    expect(rows.map((r) => words(r.querySelector('header')))).toEqual(['Billing Operational 99.67 % uptime', 'Website Down No data']);
    const bars = [...rows[0].querySelectorAll('li')];
    expect(bars.length).toBe(90);
    expect(bars[89].getAttribute('aria-label')).toBe('2026-12-04: 99.5 % uptime, 200 checks, 1 failed');
    expect(bars[0].getAttribute('aria-label')).toBe('2026-09-06: no data');
    expect(bars[89].getAttribute('tabindex')).toBe('0');
    expect(rows[0].querySelector('ol')!.getAttribute('aria-label')).toBe('Uptime of Billing on each of the last 90 days');
  });

  it('shows the details of a day when it is hovered or focused', async () => {
    await open();
    await answer();
    const bar = element().querySelectorAll('[data-monitor]')[0].querySelectorAll('li')[89];
    bar.dispatchEvent(new Event('mouseenter'));
    await stable();
    expect(words(element().querySelector('[data-day-details]'))).toBe('2026-12-04: 99.5 % uptime, 200 checks, 1 failed');
    element().querySelectorAll('[data-monitor]')[0].querySelectorAll('li')[0].dispatchEvent(new Event('focus'));
    await stable();
    expect(words(element().querySelector('[data-day-details]'))).toBe('2026-09-06: no data');
  });

  it('lists incidents with start, end or ongoing, and duration', async () => {
    await open();
    await answer();
    const items = [...element().querySelectorAll('[data-incidents] li')].map((li) => words(li));
    expect(items.length).toBe(2);
    expect(items[0]).toContain('Website');
    expect(items[0]).toContain('ongoing');
    expect(items[0]).toContain('12 min 0 s');
    expect(items[1]).toContain('Billing');
    expect(items[1]).toContain('42 min 0 s');
    expect(items[1]).not.toContain('ongoing');
  });

  it('says that there were no incidents', async () => {
    await open();
    await answer(statusPage({ incidents: [] }));
    expect(text()).toContain('No incidents in the last 90 days.');
  });

  it('says that the page does not exist, for unknown and unpublished pages alike', async () => {
    await open();
    request().flush(problem('status_page_not_found'), { status: 404, statusText: 'x' });
    await stable();
    expect(text()).toContain('This status page does not exist.');
    expect(element().querySelector('button')).toBeNull();
  });

  it('offers a retry when the page cannot be loaded', async () => {
    await open();
    request().flush(problem('internal_error'), { status: 500, statusText: 'x' });
    await stable();
    expect(element().querySelector('[role=alert]')).not.toBeNull();
    (element().querySelector('[role=alert] button') as HTMLButtonElement).click();
    await stable();
    await answer();
    expect(words(element().querySelector('h1'))).toBe('Acme status');
  });

  it('asks search engines not to index the page when it says so, and forgets it when left', async () => {
    await open();
    await answer(statusPage({ noIndex: true }));
    expect(TestBed.inject(Meta).getTag('name="robots"')?.content).toBe('noindex');
    harness.fixture.destroy();
    expect(TestBed.inject(Meta).getTag('name="robots"')).toBeNull();
  });

  it('does not add a robots tag for pages that may be indexed', async () => {
    await open();
    await answer();
    expect(TestBed.inject(Meta).getTag('name="robots"')).toBeNull();
  });

  it('sends no token and starts no refresh, also for a signed-in user with an expired token', async () => {
    await open(true);
    const pending = request();
    expect(pending.request.headers.has('Authorization')).toBe(false);
    pending.flush(statusPage());
    await stable();
    http.expectNone('/api/v1/auth/refresh');
  });
});

describe('Uptime bars', () => {
  it('grades a day by its uptime, and a day without checks as no data', () => {
    expect([null, 100, 99.99, 99, 98.99, 0].map((u) => barLevel({ date: 'x', checks: u === null ? 0 : 1, failures: 0, uptimePercent: u }))).toEqual([
      'none', 'good', 'minor', 'minor', 'major', 'major',
    ]);
  });

  it('describes a day in words', () => {
    expect(dayLabel({ date: '2026-12-01', checks: 1, failures: 0, uptimePercent: 100 })).toBe('2026-12-01: 100 % uptime, 1 check, 0 failed');
  });
});
