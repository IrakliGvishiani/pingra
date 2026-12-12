import { HttpTestingController } from '@angular/common/http/testing';
import { Component } from '@angular/core';
import { ComponentFixture, TestBed } from '@angular/core/testing';
import { MATERIAL_ANIMATIONS } from '@angular/material/core';
import { provideRouter } from '@angular/router';
import { Boundaries, accessToken, problem, session, settle, words } from '../../../testing/fakes';
import { PlanLimitsDto, PlatformOrganizationDto } from '../../core/api/models';
import { AuthService } from '../../core/auth/auth.service';
import { ConfirmService, Confirmation } from '../../core/ui/confirm-dialog';
import { AdminPage } from './admin-page';

@Component({ template: '' })
class Empty {}

const ORGS = '/api/v1/admin/organizations';
const PLANS = '/api/v1/admin/plans';

const FREE: PlanLimitsDto = {
  id: 'p-free',
  name: 'Free',
  maxMonitors: 5,
  minIntervalSeconds: 300,
  rawRetentionDays: 7,
  maxChannels: 1,
  maxApiKeys: 1,
  maxStatusPages: 1,
  apiRequestsPerMinute: 60,
};
const PRO: PlanLimitsDto = {
  id: 'p-pro',
  name: 'Pro',
  maxMonitors: 50,
  minIntervalSeconds: 30,
  rawRetentionDays: 30,
  maxChannels: 10,
  maxApiKeys: 10,
  maxStatusPages: 5,
  apiRequestsPerMinute: 600,
};

function row(changes: Partial<PlatformOrganizationDto> = {}): PlatformOrganizationDto {
  return {
    id: 'o-1',
    name: 'Acme',
    slug: 'acme',
    planId: FREE.id,
    planName: 'Free',
    ownerEmail: 'owner@example.com',
    monitorCount: 3,
    createdAt: '2026-11-01T10:00:00Z',
    ...changes,
  };
}

function listed(items: PlatformOrganizationDto[], pageNumber = 1, totalCount = items.length) {
  return { items, page: pageNumber, pageSize: 20, totalCount };
}

describe('Platform admin page', () => {
  let env: Boundaries;
  let http: HttpTestingController;
  let fixture: ComponentFixture<AdminPage>;
  let asked: Confirmation[];
  let confirmed: boolean;

  async function open(
    items: PlatformOrganizationDto[] = [row(), row({ id: 'o-2', name: 'Beta', slug: 'beta', planId: PRO.id, planName: 'Pro' })],
    totalCount = items.length,
  ) {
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
    http.expectOne('/api/v1/auth/login').flush(session(accessToken('root', true)));
    fixture = TestBed.createComponent(AdminPage);
    await stable();
    http.expectOne(PLANS).flush([FREE, PRO]);
    expectList(1).flush(listed(items, 1, totalCount));
    await stable();
  }

  afterEach(() => http.verify());

  async function stable(): Promise<void> {
    await settle();
    await fixture.whenStable();
    await settle();
  }

  const element = () => fixture.nativeElement as HTMLElement;
  const text = () => words(element());
  const rows = () => [...element().querySelectorAll<HTMLElement>('[data-organization]')];
  const picker = (index: number) => rows()[index].querySelector<HTMLSelectElement>('select')!;
  const change = (index: number) => rows()[index].querySelector<HTMLButtonElement>('button[data-change]')!;
  const expectList = (pageNumber: number) =>
    http.expectOne((r) => r.url === ORGS && r.params.get('page') === `${pageNumber}` && r.params.get('pageSize') === '20');

  async function choose(index: number, plan: string): Promise<void> {
    picker(index).value = plan;
    picker(index).dispatchEvent(new Event('change'));
    await stable();
  }

  it('lists every organization with owner, monitor count and plan', async () => {
    await open();

    expect(rows().map((r) => words(r))).toEqual([
      expect.stringMatching(/^Acme acme owner@example\.com · 3 monitors · since .*Free/),
      expect.stringMatching(/^Beta beta owner@example\.com · 3 monitors · since .*Pro/),
    ]);
    expect(picker(0).value).toBe('Free');
    expect([...picker(0).options].map((o) => o.text)).toEqual(['Free', 'Pro']);
  });

  it('offers no payment or billing of any kind', async () => {
    await open();
    expect(text().toLowerCase()).not.toMatch(/payment|billing|credit card|price|checkout|invoice/);
    expect(element().querySelector('input')).toBeNull();
  });

  it('enables the change only when another plan is chosen', async () => {
    await open();
    expect(change(0).disabled).toBe(true);

    await choose(0, 'Pro');
    expect(change(0).disabled).toBe(false);

    await choose(0, 'Free');
    expect(change(0).disabled).toBe(true);
  });

  it('changes the plan after a confirmation that names both plans, and shows the new plan', async () => {
    await open();
    await choose(0, 'Pro');

    change(0).click();
    await stable();

    expect(asked).toEqual([expect.objectContaining({ title: 'Change the plan of Acme?', action: 'Change plan' })]);
    expect(asked[0].message).toContain('from Free to Pro');
    const request = http.expectOne(`${ORGS}/o-1/plan`);
    expect(request.request.method).toBe('PATCH');
    expect(request.request.body).toEqual({ plan: 'Pro' });
    request.flush(row({ planId: PRO.id, planName: 'Pro', monitorCount: 4 }));
    await stable();

    expect(words(rows()[0])).toContain('4 monitors');
    expect(picker(0).value).toBe('Pro');
    expect(change(0).disabled).toBe(true);
    expect(env.toast.messages).toEqual(['Acme now has the Pro plan.']);
  });

  it('says before a downgrade that nothing is deleted and what is limited', async () => {
    await open();
    await choose(1, 'Free');

    change(1).click();
    await stable();

    expect(asked[0].message).toContain('from Pro to Free');
    expect(asked[0].message).toContain('Nothing is deleted');
    expect(asked[0].message).toContain('new monitors, channels, API keys and status pages above the Free limits are refused');
    http.expectOne(`${ORGS}/o-2/plan`).flush(row({ id: 'o-2', name: 'Beta', planId: FREE.id, planName: 'Free' }));
    await stable();
  });

  it('sends nothing when the confirmation is cancelled', async () => {
    await open();
    confirmed = false;
    await choose(0, 'Pro');

    change(0).click();
    await stable();

    http.expectNone(`${ORGS}/o-1/plan`);
    expect(picker(0).value).toBe('Pro');
  });

  it('shows a refusal and keeps the old plan', async () => {
    await open();
    await choose(0, 'Pro');

    change(0).click();
    await stable();
    http.expectOne(`${ORGS}/o-1/plan`).flush(problem('forbidden'), { status: 403, statusText: 'Forbidden' });
    await stable();

    expect(env.toast.messages).toEqual(['Your role does not allow this. It may have changed meanwhile.']);
    expect(words(rows()[0])).toContain('Free');
    expect(text()).not.toContain('Server text');
  });

  it('shows no paging for a single page', async () => {
    await open([row()]);
    expect(element().querySelector('button[data-next]')).toBeNull();
  });

  it('pages through the organizations', async () => {
    await open(
      Array.from({ length: 20 }, (_, i) => row({ id: `o-${i}`, name: `Org ${i}` })),
      25,
    );
    expect(text()).toContain('Page 1 of 2');

    element().querySelector<HTMLButtonElement>('button[data-next]')!.click();
    await stable();
    expectList(2).flush(listed([row({ id: 'o-last', name: 'Last' })], 2, 25));
    await stable();

    expect(rows().map((r) => r.querySelector('strong')!.textContent)).toEqual(['Last']);
    expect(text()).toContain('Page 2 of 2');
    expect(element().querySelector<HTMLButtonElement>('button[data-next]')!.disabled).toBe(true);
  });
});
