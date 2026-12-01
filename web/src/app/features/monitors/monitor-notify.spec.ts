import { HttpTestingController } from '@angular/common/http/testing';
import { Component } from '@angular/core';
import { ComponentFixture, TestBed } from '@angular/core/testing';
import { provideRouter } from '@angular/router';
import { Boundaries, accessToken, channel, organization, page, problem, session, settle } from '../../../testing/fakes';
import { AuthService } from '../../core/auth/auth.service';
import { CurrentOrganization } from '../../core/organizations/current-organization';
import { MonitorNotify } from './monitor-notify';

@Component({ template: '' })
class Empty {}

const ORG = '/api/v1/organizations/id-acme';
const SELECTION = `${ORG}/monitors/m-1/channels`;

describe('Notify section', () => {
  let env: Boundaries;
  let http: HttpTestingController;
  let fixture: ComponentFixture<MonitorNotify>;

  beforeEach(async () => {
    env = new Boundaries();
    TestBed.configureTestingModule({ providers: [...env.providers(), provideRouter([{ path: '**', component: Empty }])] });
    http = TestBed.inject(HttpTestingController);
    TestBed.inject(AuthService).login('x', 'x').subscribe();
    http.expectOne('/api/v1/auth/login').flush(session(accessToken()));
    const selecting = TestBed.inject(CurrentOrganization).select('id-acme');
    http.expectOne(ORG).flush(organization('Member'));
    await selecting;
    fixture = TestBed.createComponent(MonitorNotify);
    fixture.componentRef.setInput('organizationId', 'id-acme');
    fixture.componentRef.setInput('slug', 'acme');
    fixture.componentRef.setInput('monitorId', 'm-1');
    await stable();
  });

  async function stable(): Promise<void> {
    await settle();
    await fixture.whenStable();
  }

  const element = () => fixture.nativeElement as HTMLElement;
  const text = () => element().textContent!.replace(/\s+/g, ' ');
  const boxes = () => [...element().querySelectorAll<HTMLInputElement>('input[type=checkbox]')];
  const save = () => element().querySelector<HTMLButtonElement>('button[matButton]')!;
  const answer = async (channels: unknown[], channelIds: string[] = []) => {
    http.expectOne((r) => r.url === `${ORG}/channels`).flush(page(...channels));
    http.expectOne((r) => r.url === SELECTION && r.method === 'GET').flush({ channelIds });
    await stable();
  };
  const CHANNELS = [
    channel({ id: 'all', name: 'All' }),
    channel({ id: 'a', name: 'A', scope: 'Selected' }),
    channel({ id: 'b', name: 'B', scope: 'Selected', isEnabled: false }),
  ];

  it('shows what is selected, and channels for all monitors as fixed', async () => {
    await answer(CHANNELS, ['a']);
    expect(boxes().map((b) => [b.checked, b.disabled])).toEqual([[true, true], [true, false], [false, false]]);
    expect(text()).toContain('All monitors');
    expect(text()).toContain('Disabled');
    expect(save().disabled).toBe(true);
  });

  it('saves the selection', async () => {
    await answer(CHANNELS, ['a']);
    boxes()[1].click();
    boxes()[2].click();
    await stable();
    save().click();
    await stable();
    const request = http.expectOne((r) => r.url === SELECTION && r.method === 'PUT');
    expect(request.request.body).toEqual({ channelIds: ['b'] });
    request.flush({ channelIds: ['b'] });
    await stable();
    await answer(CHANNELS, ['b']);
    expect(env.toast.messages).toEqual(['The channels were saved.']);
    expect(save().disabled).toBe(true);
  });

  it('can be changed back without saving', async () => {
    await answer(CHANNELS, ['a']);
    boxes()[2].click();
    await stable();
    expect(save().disabled).toBe(false);
    boxes()[2].click();
    await stable();
    expect(save().disabled).toBe(true);
  });

  it('explains that there are no channels', async () => {
    await answer([]);
    expect(text()).toContain('There are no alert channels yet.');
    expect(element().querySelector('a')!.getAttribute('href')).toBe('/o/acme/channels');
  });

  it('shows what is true when saving fails', async () => {
    await answer(CHANNELS, ['a']);
    boxes()[2].click();
    await stable();
    save().click();
    await stable();
    http
      .expectOne((r) => r.method === 'PUT')
      .flush(problem('validation_failed', { channelIds: [{ code: 'invalid_value', message: 'x' }] }), { status: 400, statusText: 'x' });
    await stable();
    await answer([CHANNELS[0]], []);
    expect(env.toast.messages).toEqual(['Please check the highlighted fields.']);
    expect(boxes().length).toBe(1);
  });

  it('can be tried again when loading fails', async () => {
    http.expectOne((r) => r.url === `${ORG}/channels`).flush(problem('internal_error'), { status: 500, statusText: 'x' });
    await stable();
    http.match(() => true);
    element().querySelector<HTMLButtonElement>('button')!.click();
    await stable();
    await answer(CHANNELS);
    expect(boxes().length).toBe(3);
  });
});
