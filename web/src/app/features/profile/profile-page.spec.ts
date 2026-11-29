import { HttpTestingController } from '@angular/common/http/testing';
import { ComponentFixture, TestBed } from '@angular/core/testing';
import { provideRouter } from '@angular/router';
import { Boundaries, problem, session, settle } from '../../../testing/fakes';
import { AuthService } from '../../core/auth/auth.service';
import { ProfileStore } from '../../core/auth/profile.store';
import { ProfilePage } from './profile-page';

const ME = { id: 'alice', email: 'alice@example.com', displayName: 'Alice', isPlatformAdmin: false };
const CHANGE = '/api/v1/auth/change-password';

describe('Profile', () => {
  let env: Boundaries;
  let http: HttpTestingController;
  let fixture: ComponentFixture<ProfilePage>;

  beforeEach(async () => {
    env = new Boundaries();
    TestBed.configureTestingModule({ providers: [...env.providers(), provideRouter([])] });
    http = TestBed.inject(HttpTestingController);
    TestBed.inject(AuthService).login('x', 'x').subscribe();
    http.expectOne('/api/v1/auth/login').flush(session());
    fixture = TestBed.createComponent(ProfilePage);
    await settle();
    http.expectOne('/api/v1/auth/me').flush(ME);
    await stable();
  });

  async function stable(): Promise<void> {
    await settle();
    await fixture.whenStable();
  }

  const element = () => fixture.nativeElement as HTMLElement;
  const input = (name: string) => element().querySelector<HTMLInputElement>(`[formControlName=${name}]`)!;

  async function fill(values: Record<string, string>): Promise<void> {
    for (const [name, value] of Object.entries(values)) {
      input(name).value = value;
      input(name).dispatchEvent(new Event('input'));
    }
    await stable();
  }

  async function click(label: string): Promise<void> {
    [...element().querySelectorAll('button')].find((b) => b.textContent!.trim() === label)!.click();
    await stable();
  }

  it('renames, and the header follows', async () => {
    expect(input('displayName').value).toBe('Alice');
    await fill({ displayName: 'Alice B' });
    await click('Save name');
    const request = http.expectOne('/api/v1/auth/me');
    expect(request.request.method).toBe('PATCH');
    request.flush({ ...ME, displayName: 'Alice B' });
    await stable();
    expect(TestBed.inject(ProfileStore).name()).toBe('Alice B');
  });

  it('changes the password and empties the form without showing errors', async () => {
    await fill({ currentPassword: 'old', newPassword: 'new' });
    await click('Change password');
    const request = http.expectOne(CHANGE);
    expect(request.request.body).toEqual({ currentPassword: 'old', newPassword: 'new' });
    request.flush(null, { status: 204, statusText: 'x' });
    await stable();

    expect([input('currentPassword').value, input('newPassword').value]).toEqual(['', '']);
    expect(element().querySelector('mat-error')).toBeNull();
    expect(env.toast.messages.length).toBe(1);
  });

  it('explains a wrong current password and keeps the session', async () => {
    await fill({ currentPassword: 'wrong', newPassword: 'new' });
    await click('Change password');
    http.expectOne(CHANGE).flush(problem('wrong_current_password'), { status: 400, statusText: 'x' });
    await stable();
    expect(element().textContent).toContain('The current password is wrong');
    expect(TestBed.inject(AuthService).isAuthenticated()).toBe(true);
  });
});
