import { HttpTestingController } from '@angular/common/http/testing';
import { Component, Type } from '@angular/core';
import { ComponentFixture, TestBed } from '@angular/core/testing';
import { provideRouter, Router } from '@angular/router';
import { Boundaries, accessToken, organization, page, problem, session, settle } from '../../../testing/fakes';
import { Role } from '../../core/api/models';
import { AuthService } from '../../core/auth/auth.service';
import { CurrentOrganization } from '../../core/organizations/current-organization';
import { ConfirmService, Confirmation } from '../../core/ui/confirm-dialog';
import { Shell } from '../../layout/shell';
import { InvitationsPage } from './invitations-page';
import { MembersPage } from './members-page';
import { SettingsPage } from './settings-page';

@Component({ template: '' })
class Empty {}

const ORG = '/api/v1/organizations/id-acme';
const MEMBERS = [
  { userId: 'alice', email: 'alice@example.com', displayName: 'Alice', role: 'Owner', joinedAt: '2026-11-01T00:00:00Z' },
  { userId: 'adam', email: 'adam@example.com', displayName: 'Adam', role: 'Admin', joinedAt: '2026-11-02T00:00:00Z' },
  { userId: 'mia', email: 'mia@example.com', displayName: 'Mia', role: 'Member', joinedAt: '2026-11-03T00:00:00Z' },
  { userId: 'vic', email: 'vic@example.com', displayName: 'Vic', role: 'Viewer', joinedAt: '2026-11-04T00:00:00Z' },
];
const INVITATION = {
  id: 'inv-1', email: 'new@example.com', role: 'Viewer', status: 'Pending', invitedBy: 'alice',
  createdAt: '2026-11-01T00:00:00Z', expiresAt: '2026-11-08T00:00:00Z',
};
const USER: Record<Role, string> = { Owner: 'alice', Admin: 'adam', Member: 'mia', Viewer: 'vic' };
const ROLES: Role[] = ['Owner', 'Admin', 'Member', 'Viewer'];

describe('Organization pages', () => {
  let env: Boundaries;
  let http: HttpTestingController;
  let fixture: ComponentFixture<unknown>;
  let asked: Confirmation[];
  let confirmed: boolean;

  async function show(component: Type<unknown>, role: Role): Promise<void> {
    env = new Boundaries();
    asked = [];
    confirmed = true;
    TestBed.configureTestingModule({
      providers: [
        ...env.providers(),
        provideRouter([{ path: '**', component: Empty }]),
        { provide: ConfirmService, useValue: { ask: async (c: Confirmation) => (asked.push(c), confirmed) } },
      ],
    });
    http = TestBed.inject(HttpTestingController);
    TestBed.inject(AuthService).login('x', 'x').subscribe();
    http.expectOne('/api/v1/auth/login').flush(session(accessToken(USER[role])));
    const selecting = TestBed.inject(CurrentOrganization).select('id-acme');
    http.expectOne(ORG).flush(organization(role));
    await selecting;
    fixture = TestBed.createComponent(component);
    await stable();
  }

  async function stable(): Promise<void> {
    await settle();
    await fixture.whenStable();
  }

  async function answerMembers(members: unknown[] = MEMBERS): Promise<void> {
    http.expectOne((r) => r.url === `${ORG}/members`).flush(page(...members));
    await stable();
  }

  const element = () => fixture.nativeElement as HTMLElement;
  const text = () => element().textContent!.replace(/\s+/g, ' ');
  const labels = (prefix: string) =>
    [...element().querySelectorAll('[aria-label]')].map((e) => e.getAttribute('aria-label')!).filter((l) => l.startsWith(prefix));
  const click = async (label: string) => {
    const target = [...element().querySelectorAll<HTMLElement>('button')].find(
      (b) => b.getAttribute('aria-label') === label || b.textContent!.trim() === label,
    );
    target!.click();
    await stable();
  };

  describe('navigation', () => {
    const expected: Record<Role, string[]> = {
      Owner: ['Overview', 'Monitors', 'Requests', 'Incidents', 'Channels', 'Status pages', 'API keys', 'Members', 'Invitations', 'Settings'],
      Admin: ['Overview', 'Monitors', 'Requests', 'Incidents', 'Channels', 'Status pages', 'API keys', 'Members', 'Invitations'],
      Member: ['Overview', 'Monitors', 'Requests', 'Incidents', 'Channels', 'Status pages', 'Members'],
      Viewer: ['Overview', 'Monitors', 'Incidents', 'Channels', 'Status pages', 'Members'],
    };
    for (const role of ROLES) {
      it(`offers a ${role} only what the role can use`, async () => {
        await show(Shell, role);
        const items = [...element().querySelectorAll('nav [matListItemTitle]')].map((e) => e.textContent!.trim());
        expect(items).toEqual(expected[role]);
      });
    }
  });

  describe('members', () => {
    const removable: Record<Role, string[]> = {
      Owner: ['Remove Adam', 'Remove Mia', 'Remove Vic'],
      Admin: ['Remove Mia', 'Remove Vic'],
      Member: [],
      Viewer: [],
    };
    for (const role of ROLES) {
      it(`shows a ${role} the matching actions`, async () => {
        await show(MembersPage, role);
        await answerMembers();
        expect(labels('Remove ')).toEqual(removable[role]);
        expect(labels('Role of ').length).toBe(role === 'Owner' ? 4 : 0);
        expect(text()).toContain('Leave organization');
      });
    }

    it('has loading, error with retry, and empty states', async () => {
      await show(MembersPage, 'Owner');
      expect(element().querySelector('mat-spinner')).not.toBeNull();
      http.expectOne((r) => r.url === `${ORG}/members`).flush(problem('internal_error'), { status: 500, statusText: 'x' });
      await stable();
      expect(text()).toContain('Something went wrong on our side');
      expect(text()).not.toContain('Server text');

      await click('Try again');
      await answerMembers([]);
      expect(text()).toContain('There are no members.');
    });

    it('removes a member after a confirmation', async () => {
      await show(MembersPage, 'Owner');
      await answerMembers();
      await click('Remove Mia');
      const request = http.expectOne(`${ORG}/members/mia`);
      expect(request.request.method).toBe('DELETE');
      request.flush(null, { status: 204, statusText: 'x' });
      await stable();
      await answerMembers(MEMBERS.filter((m) => m.userId !== 'mia'));

      expect(asked[0].message).toContain('mia@example.com');
      expect(text()).not.toContain('Mia');
    });

    it('does nothing without the confirmation', async () => {
      await show(MembersPage, 'Owner');
      await answerMembers();
      confirmed = false;
      await click('Remove Mia');
      http.expectNone(`${ORG}/members/mia`);
    });

    it('reloads the role after a 403 and hides what is no longer allowed', async () => {
      await show(MembersPage, 'Admin');
      await answerMembers();
      await click('Remove Mia');
      http.expectOne(`${ORG}/members/mia`).flush(problem('forbidden'), { status: 403, statusText: 'x' });
      await stable();
      http.expectOne(ORG).flush(organization('Viewer'));
      await stable();
      await answerMembers();

      expect(env.toast.messages).toEqual(['Your role does not allow this. It may have changed meanwhile.']);
      expect(labels('Remove ')).toEqual([]);
    });

    it('leaves the page when the organization is gone', async () => {
      await show(MembersPage, 'Owner');
      await answerMembers();
      await click('Remove Mia');
      http.expectOne(`${ORG}/members/mia`).flush(problem('not_found'), { status: 404, statusText: 'x' });
      await stable();
      http.expectOne((r) => r.url === '/api/v1/organizations').flush(page());
      await stable();
      expect(TestBed.inject(Router).url).toBe('/organizations/gone');
    });

    it('stays when only the member is gone', async () => {
      await show(MembersPage, 'Owner');
      await answerMembers();
      await click('Remove Mia');
      http.expectOne(`${ORG}/members/mia`).flush(problem('member_not_found'), { status: 404, statusText: 'x' });
      await stable();
      await answerMembers(MEMBERS.slice(0, 2));
      expect(env.toast.messages).toEqual(['This person is no longer a member.']);
      expect(TestBed.inject(CurrentOrganization).organization()).not.toBeNull();
    });

    for (const role of ROLES) {
      it(`lets a ${role} leave`, async () => {
        await show(MembersPage, role);
        await answerMembers();
        await click('Leave organization');
        const request = http.expectOne(`${ORG}/members/me`);
        expect(request.request.method).toBe('DELETE');
        request.flush(null, { status: 204, statusText: 'x' });
        await stable();
        http.expectOne((r) => r.url === '/api/v1/organizations').flush(page());
        expect(TestBed.inject(CurrentOrganization).organization()).toBeNull();
      });
    }

    it('explains that the last Owner cannot leave', async () => {
      await show(MembersPage, 'Owner');
      await answerMembers();
      await click('Leave organization');
      http.expectOne(`${ORG}/members/me`).flush(problem('last_owner'), { status: 409, statusText: 'x' });
      await stable();
      expect(env.toast.messages).toEqual(['An organization must always have at least one Owner.']);
      expect(TestBed.inject(CurrentOrganization).organization()).not.toBeNull();
    });
  });

  describe('invitations', () => {
    const answer = async (...items: unknown[]) => {
      http.expectOne((r) => r.url === `${ORG}/invitations` && r.method === 'GET').flush(page(...items));
      await stable();
    };

    for (const role of ['Member', 'Viewer'] as const) {
      it(`asks for nothing and offers nothing to a ${role}`, async () => {
        await show(InvitationsPage, role);
        http.expectNone((r) => r.url.endsWith('/invitations'));
        expect(element().querySelector('form')).toBeNull();
        expect(text()).toContain('Only Owners and Admins');
      });
    }

    it('lists open invitations and revokes one', async () => {
      await show(InvitationsPage, 'Admin');
      await answer(INVITATION);
      expect(text()).toContain('new@example.com');
      await click('Revoke the invitation for new@example.com');
      http.expectOne(`${ORG}/invitations/inv-1`).flush(null, { status: 204, statusText: 'x' });
      await stable();
      await answer();
      expect(text()).toContain('There are no open invitations.');
    });

    it('is ready for the next invitation after a success, without showing errors', async () => {
      await show(InvitationsPage, 'Owner');
      await answer();
      const input = element().querySelector<HTMLInputElement>('input[type=email]')!;
      input.value = 'new@example.com';
      input.dispatchEvent(new Event('input'));
      await click('Invite');
      http.expectOne((r) => r.url === `${ORG}/invitations` && r.method === 'POST').flush(INVITATION);
      await stable();
      await answer(INVITATION);

      expect(input.value).toBe('');
      expect(element().querySelector('mat-error')).toBeNull();
      expect(text()).toContain('new@example.com');
    });

    it('shows the field errors and conflicts of the API', async () => {
      await show(InvitationsPage, 'Owner');
      await answer();
      const input = element().querySelector<HTMLInputElement>('input[type=email]')!;
      const submit = async (errorBody: object, status: number) => {
        input.value = 'new@example.com';
        input.dispatchEvent(new Event('input'));
        await click('Invite');
        const request = http.expectOne((r) => r.url === `${ORG}/invitations` && r.method === 'POST');
        expect(request.request.body).toEqual({ email: 'new@example.com', role: 'Member' });
        request.flush(errorBody, { status, statusText: 'x' });
        await stable();
      };

      await submit(problem('validation_failed', { email: [{ code: 'invalid_format', message: 'x' }] }), 400);
      expect(element().querySelector('mat-error')?.textContent).toContain('This does not have the right format.');

      await submit(problem('invitation_already_pending'), 409);
      expect(text()).toContain('There is already a pending invitation for this address.');
    });
  });

  describe('settings', () => {
    for (const role of ['Admin', 'Member', 'Viewer'] as const) {
      it(`offers nothing to a ${role}`, async () => {
        await show(SettingsPage, role);
        expect(element().querySelectorAll('form, button').length).toBe(0);
        http.expectNone((r) => r.url.endsWith('/members'));
      });
    }

    it('requires the typed name before deleting', async () => {
      await show(SettingsPage, 'Owner');
      await answerMembers();
      await click('Delete organization');
      expect(asked[0].typeToConfirm).toBe('Name acme');
      http.expectOne(ORG).flush(null, { status: 204, statusText: 'x' });
    });

    it('shows a taken address at the form', async () => {
      await show(SettingsPage, 'Owner');
      await answerMembers();
      await click('Save');
      const request = http.expectOne(ORG);
      expect(request.request.method).toBe('PATCH');
      request.flush(problem('slug_taken'), { status: 409, statusText: 'x' });
      await stable();
      expect(text()).toContain('This address is already taken.');
    });

    it('cannot transfer to oneself, and explains the missing second member', async () => {
      await show(SettingsPage, 'Owner');
      await answerMembers(MEMBERS.slice(0, 1));
      expect(text()).toContain('Invite someone first.');
    });
  });
});
