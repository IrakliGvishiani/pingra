import { HttpTestingController } from '@angular/common/http/testing';
import { Component } from '@angular/core';
import { TestBed } from '@angular/core/testing';
import { Router, provideRouter, withComponentInputBinding } from '@angular/router';
import { RouterTestingHarness } from '@angular/router/testing';
import { Boundaries, accessToken, delivery, incident, monitor, monitorList, organization, problem, session, settle, words } from '../../../testing/fakes';
import { Role } from '../../core/api/models';
import { AuthService } from '../../core/auth/auth.service';
import { CurrentOrganization } from '../../core/organizations/current-organization';
import { OverviewPage } from '../organization/overview-page';
import { INCIDENT_ROUTES } from './incidents.routes';

@Component({ template: 'fell through' })
class Other {}

const ORG = '/api/v1/organizations/id-acme';
const INCIDENTS = `${ORG}/incidents`;
const ID = '019ad0a8-0000-7000-8000-0000000000a1';
const NOT_FOUND = { status: 404, statusText: 'x' };
const FAILED = { status: 500, statusText: 'x' };

describe('Incident pages', () => {
  let env: Boundaries;
  let http: HttpTestingController;
  let harness: RouterTestingHarness;

  async function open(path: string, role: Role = 'Owner'): Promise<void> {
    env = new Boundaries();
    TestBed.configureTestingModule({
      providers: [
        ...env.providers(),
        provideRouter(
          [
            { path: 'o/:slug/overview', component: OverviewPage },
            { path: 'o/:slug/incidents', children: INCIDENT_ROUTES },
            { path: '**', component: Other },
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
    await harness.navigateByUrl(path);
    await stable();
  }

  async function stable(): Promise<void> {
    await settle();
    await harness.fixture.whenStable();
  }

  const element = () => harness.fixture.nativeElement as HTMLElement;
  const text = () => words(element());
  const url = () => TestBed.inject(Router).url;
  const click = async (label: string) => {
    [...element().querySelectorAll<HTMLElement>('button, a')].find((b) => b.textContent!.trim() === label)!.click();
    await stable();
  };
  const listOf = (items: unknown[], totalCount = items.length) => ({ items, page: 1, pageSize: 20, totalCount });
  const listRequest = () => http.expectOne((r) => r.url === INCIDENTS);
  const answerList = async (items: unknown[], totalCount?: number) => {
    listRequest().flush(listOf(items, totalCount));
    await stable();
  };
  const answerOne = async (changes = {}, deliveries: unknown[] = []) => {
    http.expectOne(`${INCIDENTS}/${ID}`).flush({ incident: incident({ id: ID, ...changes }), deliveries });
    await stable();
  };

  for (const path of ['not-a-uuid', `${ID}/edit`]) {
    it(`lets ${path} fall through`, async () => {
      await open(`/o/acme/incidents/${path}`);
      expect(text()).toContain('fell through');
    });
  }

  describe('list', () => {
    it('has loading, error with retry, and empty states', async () => {
      await open('/o/acme/incidents');
      expect(element().querySelector('mat-spinner')).not.toBeNull();
      listRequest().flush(problem('internal_error'), FAILED);
      await stable();
      expect(text()).toContain('Something went wrong on our side');
      await click('Try again');
      await answerList([]);
      expect(text()).toContain('There are no incidents.');
    });

    it('shows monitor, cause, duration and status', async () => {
      await open('/o/acme/incidents', 'Viewer');
      await answerList([
        incident({ id: ID }),
        incident({ id: 'b', monitorName: 'Shop', status: 'Resolved', cause: 'Tls', resolvedAt: '2026-11-29T13:57:40Z' }),
      ]);
      expect(text()).toContain('API Unexpected status code');
      expect(text()).toContain('3 min 20 s Open');
      expect(text()).toContain('Shop The secure connection failed');
      expect(text()).toContain('2 h 1 min Resolved');
      expect(element().querySelector('ul a')!.getAttribute('href')).toBe(`/o/acme/incidents/${ID}`);
    });

    it('filters through the address', async () => {
      await open('/o/acme/incidents?page=3');
      const first = listRequest();
      expect(first.request.params.get('page')).toBe('3');
      expect(first.request.params.has('status')).toBe(false);
      first.flush(listOf([incident()], 60));
      await stable();
      await click('Resolved');
      expect(url()).toBe('/o/acme/incidents?status=Resolved');
      const second = listRequest();
      expect([second.request.params.get('status'), second.request.params.get('page')]).toEqual(['Resolved', '1']);
      second.flush(listOf([]));
      await stable();
      expect(text()).toContain('No incident has this status.');
      expect(element().querySelector('[aria-pressed=true]')!.textContent!.trim()).toBe('Resolved');
    });

    for (const query of ['status=open', 'status=x', 'page=0', 'page=abc', 'page=-1']) {
      it(`ignores ${query}`, async () => {
        await open(`/o/acme/incidents?${query}`);
        const { params } = listRequest().request;
        expect([params.get('page'), params.get('status')]).toEqual(['1', null]);
      });
    }

    it('turns pages, and goes back when a page does not exist', async () => {
      await open('/o/acme/incidents');
      await answerList([incident()], 25);
      expect(text()).toContain('Page 1 of 2');
      await click('Older');
      expect(url()).toBe('/o/acme/incidents?page=2');
      await answerList([], 20);
      expect(url()).toBe('/o/acme/incidents');
    });

    it('leaves when the organization is gone', async () => {
      await open('/o/acme/incidents');
      listRequest().flush(problem('not_found'), NOT_FOUND);
      await stable();
      http.expectOne((r) => r.url === '/api/v1/organizations').flush(listOf([]));
      await stable();
      expect(url()).toBe('/organizations/gone');
    });
  });

  describe('detail', () => {
    it('shows an open incident', async () => {
      await open(`/o/acme/incidents/${ID}`);
      await answerOne({}, [delivery()]);
      expect(text()).toContain('Incident of API Open');
      expect(text()).toContain('Resolved not yet');
      expect(text()).toContain('Duration 3 min 20 s');
      expect(text()).toContain('Cause Unexpected status code');
      expect(text()).toContain('Last status code 503');
      expect(text()).toContain('Failed checks 2');
      expect(text()).not.toContain('Ended because');
      expect(element().querySelector('h1 a')!.getAttribute('href')).toBe('/o/acme/monitors/019ad0a8-0000-7000-8000-000000000001');
    });

    it('shows a resolved one', async () => {
      await open(`/o/acme/incidents/${ID}`);
      await answerOne({ status: 'Resolved', resolvedAt: '2026-11-29T11:57:10Z', resolvedReason: 'MonitorPaused', lastStatusCode: null });
      expect(text()).toContain('Duration 30 s');
      expect(text()).toContain('Ended because the monitor was paused');
      expect(text()).toContain('Last status code no answer');
      expect(text()).toContain('Nobody was told');
    });

    it('says in words what happened to every message', async () => {
      await open(`/o/acme/incidents/${ID}`);
      await answerOne({}, [
        delivery({ id: '1', status: 'Sent' }),
        delivery({ id: '2', status: 'Pending', attempts: 0, sentAt: null, nextAttemptAt: '2026-11-29T12:00:00Z' }),
        delivery({ id: '3', status: 'Failed', attempts: 2, sentAt: null, lastError: 'status_503', nextAttemptAt: '2026-11-29T12:05:00Z' }),
        delivery({ id: '4', status: 'Dead', attempts: 1, sentAt: null, lastError: 'status_404' }),
        delivery({ id: '5', status: 'Dead', attempts: 0, sentAt: null, lastError: 'channel_deleted', channelId: null, channelName: null, channelType: null }),
      ]);
      const rows = [...element().querySelectorAll('tbody tr')].map((r) => words(r));
      expect(rows.length).toBe(5);
      expect(rows[0]).toContain('Hook Webhook Opened Sent 1 Delivered.');
      expect(rows[1]).toContain('Waiting to be sent.');
      expect(rows[1]).not.toContain('Next attempt');
      expect(rows[2]).toContain('the receiver answered with status 503. It is tried again. Next attempt:');
      expect(rows[3]).toContain('Dead 1 Not delivered, and not tried again: the receiver answered with status 404.');
      expect(rows[4]).toContain('Deleted channel Opened Dead 0 Not delivered, and not tried again: the channel was deleted.');
    });

    it('brings itself up to date and stops when it is left', async () => {
      await open(`/o/acme/incidents/${ID}`);
      await answerOne();
      env.clock.advance(15_000);
      await stable();
      await answerOne({ status: 'Resolved', resolvedAt: '2026-11-29T12:00:10Z', resolvedReason: 'Recovered' });
      expect(text()).toContain('Ended because the monitor recovered');
      await harness.navigateByUrl('/elsewhere');
      env.clock.advance(60_000);
      await stable();
      http.expectNone(`${INCIDENTS}/${ID}`);
    });

    it('keeps what is shown when a refresh fails', async () => {
      await open(`/o/acme/incidents/${ID}`);
      await answerOne();
      env.clock.advance(15_000);
      await stable();
      http.expectOne(`${INCIDENTS}/${ID}`).flush(problem('internal_error'), FAILED);
      await stable();
      expect(text()).toContain('Incident of API');
    });

    it('says that an incident does not exist', async () => {
      await open(`/o/acme/incidents/${ID}`);
      http.expectOne(`${INCIDENTS}/${ID}`).flush(problem('incident_not_found'), NOT_FOUND);
      await stable();
      expect(text()).toContain('This incident does not exist any more.');
    });

    it('shows names as text', async () => {
      await open(`/o/acme/incidents/${ID}`);
      await answerOne({ monitorName: '<img src=x>' }, [delivery({ channelName: '<b>x</b>' })]);
      expect(element().querySelector('img, td b')).toBeNull();
      expect(text()).toContain('<b>x</b>');
    });
  });

  describe('overview', () => {
    const answer = async (monitors: Parameters<typeof monitorList>[0], openCount: number, last: unknown[]) => {
      http.expectOne((r) => r.url === `${ORG}/monitors`).flush(monitorList(monitors));
      http.expectOne((r) => r.url === INCIDENTS && r.params.get('status') === 'Open').flush(listOf([], openCount));
      http.expectOne((r) => r.url === INCIDENTS && !r.params.has('status')).flush(listOf(last));
      await stable();
    };

    it('counts open incidents and lists the last ones', async () => {
      await open('/o/acme/overview', 'Viewer');
      await answer([monitor()], 2, [incident({ id: ID })]);
      expect(text()).toContain('Open incidents 2');
      expect(text()).toContain('Last incidents API Unexpected status code');
      expect(text()).not.toContain('Secrets unreadable');
      expect(element().querySelector('[role=alert]')).toBeNull();
    });

    for (const [count, words] of [[1, 'one monitor'], [3, '3 monitors']] as const) {
      it(`warns about ${words} with unreadable secrets`, async () => {
        await open('/o/acme/overview');
        await answer(Array.from({ length: count }, (_, i) => monitor({ id: `m-${i}`, needsSecretReentry: true })), 0, []);
        expect(text()).toContain(`Secrets unreadable ${count}`);
        expect(element().querySelector('[role=alert]')!.textContent).toContain(`cannot read the secret settings of ${words}.`);
        expect(text()).toContain('There were no incidents.');
      });
    }

    it('shows the monitors when the incidents fail', async () => {
      await open('/o/acme/overview');
      http.expectOne((r) => r.url === `${ORG}/monitors`).flush(monitorList([monitor()]));
      http.match((r) => r.url === INCIDENTS).forEach((r) => r.flush(problem('internal_error'), FAILED));
      await stable();
      expect(text()).toContain('Monitors 1');
      expect(text()).toContain('Open incidents –');
      expect(text()).toContain('Something went wrong on our side');
    });
  });
});
