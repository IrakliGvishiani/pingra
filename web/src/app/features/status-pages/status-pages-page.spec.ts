import { HttpTestingController } from '@angular/common/http/testing';
import { Component } from '@angular/core';
import { ComponentFixture, TestBed } from '@angular/core/testing';
import { MATERIAL_ANIMATIONS } from '@angular/material/core';
import { provideRouter } from '@angular/router';
import { Boundaries, accessToken, monitor, monitorList, organization, problem, session, settle, words } from '../../../testing/fakes';
import { Role, StatusPageDto, StatusPageListItemDto } from '../../core/api/models';
import { AuthService } from '../../core/auth/auth.service';
import { CurrentOrganization } from '../../core/organizations/current-organization';
import { ConfirmService, Confirmation } from '../../core/ui/confirm-dialog';
import { StatusPagesPage } from './status-pages-page';
import { toStatusPageInput } from './status-page-form';

@Component({ template: '' })
class Empty {}

const ORG = '/api/v1/organizations/id-acme';
const PAGES = `${ORG}/status-pages`;
const ONE = `${PAGES}/p-1`;
const CONFLICT = { status: 409, statusText: 'x' };
const INVALID = { status: 400, statusText: 'x' };

function listItem(changes: Partial<StatusPageListItemDto> = {}): StatusPageListItemDto {
  return { id: 'p-1', slug: 'acme', title: 'Acme status', isPublished: false, monitors: 1, updatedAt: '2026-12-04T10:00:00Z', ...changes };
}

function statusPage(changes: Partial<StatusPageDto> = {}): StatusPageDto {
  return {
    id: 'p-1',
    slug: 'acme',
    title: 'Acme status',
    description: 'Our services',
    noIndex: true,
    isPublished: false,
    publishedAt: null,
    updatedAt: '2026-12-04T10:00:00Z',
    monitors: [{ monitorId: 'm-2', displayName: 'Public website', monitorName: 'Website' }],
    ...changes,
  };
}

describe('Status pages page', () => {
  let env: Boundaries;
  let http: HttpTestingController;
  let fixture: ComponentFixture<StatusPagesPage>;
  let asked: Confirmation[];

  async function open(role: Role = 'Owner', pages: StatusPageListItemDto[] = [listItem()]): Promise<void> {
    env = new Boundaries();
    asked = [];
    TestBed.configureTestingModule({
      providers: [
        ...env.providers(),
        provideRouter([{ path: '**', component: Empty }]),
        { provide: MATERIAL_ANIMATIONS, useValue: { animationsDisabled: true } },
        { provide: ConfirmService, useValue: { ask: async (c: Confirmation) => (asked.push(c), true) } },
      ],
    });
    http = TestBed.inject(HttpTestingController);
    TestBed.inject(AuthService).login('x', 'x').subscribe();
    http.expectOne('/api/v1/auth/login').flush(session(accessToken()));
    const selecting = TestBed.inject(CurrentOrganization).select('id-acme');
    http.expectOne(ORG).flush(organization(role));
    await selecting;
    fixture = TestBed.createComponent(StatusPagesPage);
    await stable();
    http.expectOne(PAGES).flush(pages);
    await stable();
  }

  async function stable(): Promise<void> {
    await settle();
    await fixture.whenStable();
    await settle();
  }

  const element = () => fixture.nativeElement as HTMLElement;
  const text = () => words(element());
  const button = (label: string) =>
    [...element().querySelectorAll<HTMLButtonElement>('button')].find((b) => words(b) === label || b.getAttribute('aria-label') === label);
  const click = async (label: string) => {
    button(label)!.click();
    await stable();
  };
  const input = (name: string) => element().querySelector<HTMLInputElement | HTMLTextAreaElement>(`[formcontrolname=${name}]`)!;
  const type = async (target: HTMLInputElement | HTMLTextAreaElement, value: string) => {
    target.value = value;
    target.dispatchEvent(new Event('input'));
    target.dispatchEvent(new Event('blur'));
    await stable();
  };
  const choice = (name: string) => element().querySelector<HTMLElement>(`[data-choice="${name}"]`)!;
  const answerMonitors = async () => {
    http
      .expectOne((r) => r.url === `${ORG}/monitors` && r.params.get('page') === '1')
      .flush(monitorList([monitor({ id: 'm-1', name: 'API' }), monitor({ id: 'm-2', name: 'Website' })]));
    await stable();
  };
  const openEditor = async () => {
    await click('Edit Acme status');
    http.expectOne(ONE).flush(statusPage());
    await answerMonitors();
  };

  it('lists the pages with their state and a preview link that opens the public page', async () => {
    await open('Owner', [listItem(), listItem({ id: 'p-2', slug: 'shop', title: 'Shop', isPublished: true, monitors: 3 })]);
    const rows = [...element().querySelectorAll('[data-page]')].map((r) => words(r));
    expect(rows[0]).toContain('Acme status');
    expect(rows[0]).toContain('Draft');
    expect(rows[1]).toContain('Published');
    expect(rows[1]).toContain('3 monitors');
    const link = element().querySelectorAll<HTMLAnchorElement>('[data-page] a[data-preview]')[1];
    expect(link.getAttribute('href')).toBe('/status/shop');
    expect(link.target).toBe('_blank');
    expect(link.rel).toBe('noopener');
  });

  it('says when there is no status page yet', async () => {
    await open('Owner', []);
    expect(text()).toContain('No status page yet.');
  });

  for (const role of ['Member', 'Viewer'] as const) {
    it(`shows the pages to a ${role} without offering changes`, async () => {
      await open(role);
      expect(text()).toContain('Acme status');
      expect(button('New status page')).toBeUndefined();
      expect(button('Edit Acme status')).toBeUndefined();
      expect(text()).toContain('Only Owners and Admins can change status pages.');
    });
  }

  for (const role of ['Owner', 'Admin'] as const) {
    it(`lets an ${role} create a page with chosen monitors under public names`, async () => {
      await open(role);
      await click('New status page');
      await answerMonitors();
      await type(input('slug'), 'acme-public');
      await type(input('title'), 'Acme');
      (choice('m-2').querySelector('input[type=checkbox]') as HTMLInputElement).click();
      await stable();
      const name = choice('m-2').querySelector<HTMLInputElement>('input[type=text]')!;
      expect(name.value).toBe('Website');
      await type(name, 'Public website');
      await click('Save');
      const request = http.expectOne(PAGES);
      expect(request.request.method).toBe('POST');
      expect(request.request.body).toEqual({
        slug: 'acme-public',
        title: 'Acme',
        description: null,
        noIndex: false,
        monitors: [{ monitorId: 'm-2', displayName: 'Public website' }],
      });
      request.flush(statusPage({ slug: 'acme-public', title: 'Acme' }));
      await stable();
      http.expectOne(PAGES).flush([listItem({ slug: 'acme-public', title: 'Acme' })]);
      await stable();
      expect(env.toast.messages).toContain('Status page saved.');
    });
  }

  it('says that a slug is taken, and shows field errors at their field', async () => {
    await open();
    await click('New status page');
    await answerMonitors();
    await type(input('slug'), 'taken');
    await type(input('title'), 'Acme');
    await click('Save');
    http.expectOne(PAGES).flush(problem('slug_taken'), CONFLICT);
    await stable();
    expect(words(element().querySelector('[data-editor] [role=alert]'))).toContain('This address is already taken');
    await type(input('slug'), 'status');
    await click('Save');
    http.expectOne(PAGES).flush(problem('validation_failed', { slug: [{ code: 'reserved', message: 'x' }] }), INVALID);
    await stable();
    expect(words(input('slug').closest('mat-form-field'))).toContain('This name is reserved.');
  });

  it('edits a page: the form starts with its values and saves with PUT', async () => {
    await open();
    await openEditor();
    expect(input('slug').value).toBe('acme');
    expect(input('description').value).toBe('Our services');
    expect((choice('m-2').querySelector('input[type=checkbox]') as HTMLInputElement).checked).toBe(true);
    expect(choice('m-2').querySelector<HTMLInputElement>('input[type=text]')!.value).toBe('Public website');
    expect((choice('m-1').querySelector('input[type=checkbox]') as HTMLInputElement).checked).toBe(false);
    await type(input('title'), 'New title');
    await click('Save');
    const request = http.expectOne(ONE);
    expect(request.request.method).toBe('PUT');
    expect(request.request.body.title).toBe('New title');
    expect(request.request.body.noIndex).toBe(true);
    expect(request.request.body.monitors).toEqual([{ monitorId: 'm-2', displayName: 'Public website' }]);
  });

  it('links to a live preview of the page being edited', async () => {
    await open();
    await openEditor();
    const preview = element().querySelector<HTMLAnchorElement>('[data-editor] a[data-preview]')!;
    expect(preview.getAttribute('href')).toBe('/status/acme');
    expect(preview.target).toBe('_blank');
  });

  it('publishes and unpublishes a page', async () => {
    await open();
    await openEditor();
    await click('Publish');
    const publish = http.expectOne(`${ONE}/publish`);
    expect(publish.request.method).toBe('POST');
    publish.flush(statusPage({ isPublished: true, publishedAt: '2026-12-04T10:00:00Z' }));
    await stable();
    http.expectOne(PAGES).flush([listItem({ isPublished: true })]);
    await stable();
    expect(text()).toContain('Published');
    await click('Unpublish');
    http.expectOne(`${ONE}/unpublish`).flush(statusPage());
    await stable();
    http.expectOne(PAGES).flush([listItem()]);
    await stable();
    expect(button('Publish')).toBeDefined();
  });

  it('explains why a page without monitors cannot be published', async () => {
    await open();
    await openEditor();
    await click('Publish');
    http.expectOne(`${ONE}/publish`).flush(problem('status_page_empty'), CONFLICT);
    await stable();
    expect(text()).toContain('A status page needs at least one monitor to be published.');
  });

  it('deletes a page after asking', async () => {
    await open();
    await openEditor();
    await click('Delete');
    expect(asked[0].action).toBe('Delete');
    const request = http.expectOne(ONE);
    expect(request.request.method).toBe('DELETE');
    request.flush(null);
    await stable();
    http.expectOne(PAGES).flush([]);
    await stable();
    expect(element().querySelector('[data-editor]')).toBeNull();
  });
});

describe('Status page form', () => {
  it('sends only chosen monitors in the order of the list, with trimmed names and an empty description as null', () => {
    expect(
      toStatusPageInput(
        { slug: ' acme ', title: ' Acme ', description: '  ', noIndex: true },
        [
          { monitorId: 'm-1', name: 'API', shown: false, displayName: 'x' },
          { monitorId: 'm-2', name: 'Website', shown: true, displayName: ' Site ' },
        ],
      ),
    ).toEqual({ slug: 'acme', title: 'Acme', description: null, noIndex: true, monitors: [{ monitorId: 'm-2', displayName: 'Site' }] });
  });
});
