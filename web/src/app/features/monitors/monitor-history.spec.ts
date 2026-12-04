import { HttpTestingController, TestRequest } from '@angular/common/http/testing';
import { Component } from '@angular/core';
import { ComponentFixture, TestBed } from '@angular/core/testing';
import { provideRouter } from '@angular/router';
import { Boundaries, accessToken, organization, problem, session, settle, words } from '../../../testing/fakes';
import { ChartPointDto, MonitorChartDto } from '../../core/api/models';
import { AuthService } from '../../core/auth/auth.service';
import { CurrentOrganization } from '../../core/organizations/current-organization';
import { bucketLabel, incidentBands, toChartPoints } from './history-chart';
import { MonitorHistory } from './monitor-history';

@Component({ template: '' })
class Empty {}

const ORG = '/api/v1/organizations/id-acme';
const CHART = `${ORG}/monitors/m-1/chart`;

function point(start: string, changes: Partial<ChartPointDto> = {}): ChartPointDto {
  return { start, checks: 0, failures: 0, uptimePercent: null, averageMs: null, p50Ms: null, p95Ms: null, p99Ms: null, ...changes };
}

function chart(changes: Partial<MonitorChartDto> = {}): MonitorChartDto {
  const points = [
    point('2026-12-04T08:00:00Z', { checks: 60, failures: 0, uptimePercent: 100, averageMs: 120 }),
    point('2026-12-04T09:00:00Z'),
    point('2026-12-04T10:00:00Z', { checks: 60, failures: 3, uptimePercent: 95, averageMs: 140 }),
  ];
  return {
    from: '2026-11-27T10:17:30Z',
    to: '2026-12-04T10:17:30Z',
    resolution: 'Hour',
    stepSeconds: 3600,
    summary: { checks: 120, failures: 3, uptimePercent: 97.5, averageMs: 130, p50Ms: 125, p95Ms: 180, p99Ms: 200 },
    points,
    incidents: [{ id: 'i-1', monitorId: 'm-1', startedAt: '2026-12-04T10:05:00Z', resolvedAt: null, cause: 'Timeout' }],
    incidentsTruncated: false,
    ...changes,
  };
}

describe('Monitor history', () => {
  let env: Boundaries;
  let http: HttpTestingController;
  let fixture: ComponentFixture<MonitorHistory>;

  beforeEach(async () => {
    env = new Boundaries();
    TestBed.configureTestingModule({ providers: [...env.providers(), provideRouter([{ path: '**', component: Empty }])] });
    http = TestBed.inject(HttpTestingController);
    TestBed.inject(AuthService).login('x', 'x').subscribe();
    http.expectOne('/api/v1/auth/login').flush(session(accessToken()));
    const selecting = TestBed.inject(CurrentOrganization).select('id-acme');
    http.expectOne(ORG).flush(organization('Viewer'));
    await selecting;
    fixture = TestBed.createComponent(MonitorHistory);
    fixture.componentRef.setInput('organizationId', 'id-acme');
    fixture.componentRef.setInput('monitorId', 'm-1');
    await stable();
  });

  async function stable(): Promise<void> {
    await settle();
    await fixture.whenStable();
    await settle();
  }

  const element = () => fixture.nativeElement as HTMLElement;
  const text = () => words(element());
  const pending = (): TestRequest[] => http.match((r) => r.url === CHART);
  const button = (label: string) => [...element().querySelectorAll<HTMLButtonElement>('button')].find((b) => b.textContent!.trim() === label)!;
  const answer = async (body: MonitorChartDto | null = chart(), status = 200) => {
    const requests = pending();
    expect(requests.length).toBe(1);
    requests[0].flush(status === 200 ? body : problem('internal_error'), { status, statusText: 'x' });
    await stable();
    return requests[0];
  };

  it('asks for the last 24 hours first and shows the tiles of the summary', async () => {
    expect(element().querySelector('mat-spinner')).not.toBeNull();
    const request = await answer();
    expect(request.request.params.get('range')).toBe('24h');
    expect(text()).toContain('Uptime 97.5 %');
    expect(text()).toContain('Checks 120');
    expect(text()).toContain('Failed 3');
    expect(text()).toContain('Average 130 ms');
    expect(text()).toContain('p95 180 ms');
    expect(text()).toContain('Incidents 1');
    expect(button('24 hours').getAttribute('aria-pressed')).toBe('true');
    expect(element().querySelector('mat-spinner')).toBeNull();
  });

  it('asks again when another range is picked and says which resolution it got', async () => {
    await answer();
    button('90 days').click();
    await stable();
    const request = await answer(chart({ resolution: 'Day', stepSeconds: 86400 }));
    expect(request.request.params.get('range')).toBe('90d');
    expect(button('90 days').getAttribute('aria-pressed')).toBe('true');
    expect(button('24 hours').getAttribute('aria-pressed')).toBe('false');
    expect(text()).toContain('From daily rollups.');
    expect(text()).toContain('Percentiles of rollups are estimates');
  });

  it('does not call raw percentiles estimates', async () => {
    await answer(chart({ resolution: 'Raw', stepSeconds: 300 }));
    expect(text()).toContain('From raw results.');
    expect(text()).not.toContain('estimates');
  });

  it('draws a gap, not a zero, where nothing was checked', async () => {
    await answer();
    expect(env.chart.points.map((p) => p.value)).toEqual([120, null, 140]);
    expect(env.chart.points.map((p) => p.failed)).toEqual([false, false, true]);
    const canvas = element().querySelector('canvas')!;
    expect(canvas.getAttribute('aria-label')).toBe('Average response time per hour: 3 points, 1 without checks (shown as gaps), 1 with failed checks, 1 incident shown as a band.');
  });

  it('says that there were no checks instead of showing 100 % or 0 %', async () => {
    const empty = chart({
      summary: { checks: 0, failures: 0, uptimePercent: null, averageMs: null, p50Ms: null, p95Ms: null, p99Ms: null },
      points: [point('2026-12-04T09:00:00Z')],
      incidents: [],
    });
    await answer(empty);
    expect(text()).toContain('No checks in this period.');
    expect(text()).not.toContain('100 %');
    expect(text()).not.toContain('0 %');
  });

  it('shows an error with a retry that asks again', async () => {
    await answer(null, 500);
    expect(element().querySelector('[role=alert]')).not.toBeNull();
    button('Try again').click();
    await stable();
    await answer();
    expect(text()).toContain('Uptime 97.5 %');
  });

  it('draws each incident as a band and lists it for those who cannot hover', async () => {
    await answer();
    expect(env.chart.bands.map((b) => [b.from, b.to])).toEqual([[2, 2]]);
    const list = words(element().querySelector('[aria-labelledby=incidents-in-range]'));
    expect(list).toContain('Incidents in this period');
    expect(list).toContain('Incident (Timeout):');
    expect(list).toContain('ongoing');
    expect(text()).not.toContain('newest 100');
  });

  it('says when there are more incidents than shown', async () => {
    await answer(chart({ incidentsTruncated: true }));
    expect(text()).toContain('Only the newest 100 incidents of this period are shown.');
  });

  it('has no incident list when there were none', async () => {
    await answer(chart({ incidents: [] }));
    expect(element().querySelector('[aria-labelledby=incidents-in-range]')).toBeNull();
    expect(env.chart.bands).toEqual([]);
  });

  it('keeps what is shown while a new version is read', async () => {
    await answer();
    fixture.componentRef.setInput('version', 1);
    await stable();
    expect(element().querySelector('mat-spinner')).toBeNull();
    expect(text()).toContain('Uptime 97.5 %');
    await answer(chart({ summary: { ...chart().summary, uptimePercent: 99 } }));
    expect(text()).toContain('Uptime 99 %');
    expect(env.chart.loads).toBe(1);
  });
});

describe('Points of the history chart', () => {
  it('a bucket without counted checks is a gap even if a number came with it', () => {
    const points = toChartPoints([point('2026-12-04T09:00:00Z', { checks: 0, averageMs: 0 })], 'Hour');
    expect(points[0].value).toBeNull();
  });

  it('a bucket where every check failed without a response time is marked failed, still without a value', () => {
    const points = toChartPoints([point('2026-12-04T09:00:00Z', { checks: 2, failures: 2, uptimePercent: 0 })], 'Raw');
    expect(points[0]).toEqual(expect.objectContaining({ value: null, failed: true }));
  });
});

describe('Incident markers', () => {
  // The fake clock stands at 2026-11-29T12:00:00Z.
  const NOW = new Date(Date.UTC(2026, 10, 29, 12));
  const hours = ['08', '09', '10', '11'].map((h) => point(`2026-11-29T${h}:00:00Z`, { checks: 60, averageMs: 100 }));
  const incident = (startedAt: string, resolvedAt: string | null, id = startedAt) => ({ id, monitorId: 'm-1', startedAt, resolvedAt, cause: 'Timeout' });
  const plan = (incidents: MonitorChartDto['incidents']) => chart({ resolution: 'Hour', from: '2026-11-29T08:30:00Z', to: '2026-11-29T12:00:00Z', points: hours, incidents });

  it('covers the buckets from the start to the end of each incident, the oldest first', () => {
    const bands = incidentBands(plan([incident('2026-11-29T10:05:00Z', '2026-11-29T11:00:00Z', 'b'), incident('2026-11-29T08:40:00Z', '2026-11-29T08:50:00Z', 'a')]), NOW);
    expect(bands.map((b) => [b.from, b.to])).toEqual([[0, 0], [2, 3]]);
  });

  it('says start, end and duration, or that it is ongoing', () => {
    const [resolved, ongoing] = incidentBands(plan([incident('2026-11-29T11:48:00Z', null), incident('2026-11-29T10:05:00Z', '2026-11-29T11:00:00Z')]), NOW);
    expect(resolved.label).toBe(`Incident (Timeout): ${bucketLabel('2026-11-29T10:05:00Z', 'Hour')} – ${bucketLabel('2026-11-29T11:00:00Z', 'Hour')}, 55 min 0 s`);
    expect(ongoing.label).toBe(`Incident (Timeout): ${bucketLabel('2026-11-29T11:48:00Z', 'Hour')} – ongoing, 12 min 0 s`);
    expect([ongoing.from, ongoing.to]).toEqual([3, 3]);
  });

  it('starts at the first bucket when the incident began before the chart', () => {
    const [band] = incidentBands(plan([incident('2026-11-20T00:00:00Z', '2026-11-29T09:10:00Z')]), NOW);
    expect([band.from, band.to]).toEqual([0, 1]);
    expect(band.label).toContain('9 d 9 h');
  });

  it('has no bands without points', () => {
    expect(incidentBands(chart({ points: [] }), NOW)).toEqual([]);
  });
});
