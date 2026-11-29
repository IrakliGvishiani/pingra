import { HttpTestingController } from '@angular/common/http/testing';
import { Component, Type } from '@angular/core';
import { ComponentFixture, TestBed } from '@angular/core/testing';
import { provideRouter, Router } from '@angular/router';
import { Boundaries, REJECTED, problem, session, settle } from '../../../testing/fakes';
import { ConfirmDialog } from '../../core/ui/confirm-dialog';
import { MAT_DIALOG_DATA, MatDialogRef } from '@angular/material/dialog';
import { HomePage } from '../home/home-page';
import { ForgotPasswordPage } from './forgot-password-page';
import { LoginPage } from './login-page';
import { RegisterPage } from './register-page';

@Component({ template: '' })
class Empty {}

describe('Public pages', () => {
  let env: Boundaries;
  let http: HttpTestingController;
  let fixture: ComponentFixture<unknown>;

  async function show(component: Type<unknown>, inputs: Record<string, unknown> = {}): Promise<void> {
    env ??= new Boundaries();
    TestBed.configureTestingModule({ providers: [...env.providers(), provideRouter([{ path: '**', component: Empty }])] });
    http = TestBed.inject(HttpTestingController);
    fixture = TestBed.createComponent(component);
    Object.entries(inputs).forEach(([name, value]) => fixture.componentRef.setInput(name, value));
    await stable();
  }

  beforeEach(() => (env = new Boundaries()));

  async function stable(): Promise<void> {
    await settle();
    await fixture.whenStable();
  }

  const element = () => fixture.nativeElement as HTMLElement;
  const text = () => element().textContent!.replace(/\s+/g, ' ');

  async function type(name: string, value: string): Promise<void> {
    const input = element().querySelector<HTMLInputElement>(`[formControlName=${name}]`)!;
    input.value = value;
    input.dispatchEvent(new Event('input'));
    await stable();
  }

  async function submit(): Promise<void> {
    element().querySelector<HTMLButtonElement>('button[type=submit]')!.click();
    await stable();
  }

  describe('sign in', () => {
    async function fail(code: string, status: number): Promise<void> {
      await type('email', 'a@example.com');
      await type('password', 'pw');
      await submit();
      http.expectOne('/api/v1/auth/login').flush(problem(code), { status, statusText: 'x' });
      await stable();
    }

    it('shows the agreed text for wrong credentials', async () => {
      await show(LoginPage);
      await fail('invalid_credentials', 401);
      expect(text()).toContain('Wrong credentials or the account is temporarily locked.');
      expect(text()).not.toContain('Server text');
      expect(element().querySelector('[data-testid=resend]')).toBeNull();
    });

    it('offers a new confirmation link for an unconfirmed address', async () => {
      await show(LoginPage);
      await fail('email_not_confirmed', 403);
      element().querySelector<HTMLButtonElement>('[data-testid=resend]')!.click();
      const request = http.expectOne('/api/v1/auth/resend-confirmation');
      expect(request.request.body).toEqual({ email: 'a@example.com' });
      request.flush({ status: 'accepted' }, { status: 202, statusText: 'x' });
      await stable();
      expect(text()).toContain('Check your inbox');
    });

    for (const [returnUrl, target] of [
      ['/o/acme/members', '/o/acme/members'],
      ['//evil.example', '/'],
      ['https://evil.example', '/'],
      [undefined, '/'],
    ]) {
      it(`continues to ${target} for the return URL ${returnUrl}`, async () => {
        await show(LoginPage, { returnUrl });
        await type('email', 'a@example.com');
        await type('password', 'pw');
        await submit();
        http.expectOne('/api/v1/auth/login').flush(session());
        await stable();
        expect(TestBed.inject(Router).url).toBe(target);
      });
    }

    it('continues with a pending invitation first', async () => {
      env.session.setItem('pingra.pending-invitation', 'tok-1');
      await show(LoginPage, { returnUrl: '/profile' });
      expect(text()).toContain('continue with your invitation');
      await type('email', 'a@example.com');
      await type('password', 'pw');
      await submit();
      http.expectOne('/api/v1/auth/login').flush(session());
      await stable();
      expect(TestBed.inject(Router).url).toBe('/invitations/accept');
    });

    it('sends nothing while a field is missing', async () => {
      await show(LoginPage);
      await submit();
      http.expectNone('/api/v1/auth/login');
      expect(text()).toContain('This field is required.');
    });
  });

  describe('register', () => {
    async function fill(): Promise<void> {
      await type('displayName', 'Alice');
      await type('email', 'a@example.com');
      await type('password', 'short');
    }

    it('shows the password rules live', async () => {
      await show(RegisterPage);
      const met = () => [...element().querySelectorAll('app-password-rules li.met')].length;
      expect(met()).toBe(0);
      await type('password', 'abc');
      expect(met()).toBe(1);
      await type('password', 'Abcdefghi1!');
      expect(met()).toBe(5);
    });

    it('lets the API decide about the password and shows all its codes', async () => {
      await show(RegisterPage);
      await fill();
      await submit();
      http.expectOne('/api/v1/auth/register').flush(
        problem('validation_failed', {
          password: [
            { code: 'password_too_short', message: 'x' },
            { code: 'brand_new_rule', message: 'Server text' },
          ],
        }),
        { status: 400, statusText: 'x' },
      );
      await stable();
      expect(element().querySelector('mat-error')?.textContent?.trim()).toBe('Use at least 10 characters. This value is not valid.');
    });

    it('answers generically, without repeating the address', async () => {
      await show(RegisterPage);
      await fill();
      await submit();
      http.expectOne('/api/v1/auth/register').flush({ status: 'accepted' }, { status: 202, statusText: 'x' });
      await stable();
      expect(text()).toContain('Check your inbox');
      expect(text()).toContain('If this address can be registered');
    });
  });

  it('forgot password answers generically', async () => {
    await show(ForgotPasswordPage);
    await type('email', 'a@example.com');
    await submit();
    http.expectOne('/api/v1/auth/forgot-password').flush({ status: 'accepted' }, { status: 202, statusText: 'x' });
    await stable();
    expect(text()).toContain('If there is an account with this address');
  });

  it('a network error is shown at the form and the input is kept', async () => {
    await show(LoginPage);
    await type('email', 'a@example.com');
    await type('password', 'pw');
    await submit();
    http.expectOne('/api/v1/auth/login').flush(null, REJECTED);
    await stable();
    expect(text()).toContain('Something went wrong. Please try again.');
    expect(element().querySelector<HTMLInputElement>('[formControlName=email]')!.value).toBe('a@example.com');
  });

  describe('API status', () => {
    it('shows the answer with the time of the clock', async () => {
      await show(HomePage);
      http.expectOne('/health/live').flush({ status: 'Healthy', totalDurationMs: 0, checks: [] });
      await stable();
      const expected = env.clock.now().toLocaleTimeString('en-US', { hour: 'numeric', minute: '2-digit', second: '2-digit' });
      expect(text().replace(/\s/g, ' ')).toContain(`Checked at ${expected.replace(/\s/g, ' ')}`);
      expect(text()).toContain('Healthy');
    });

    it('can be retried after an error', async () => {
      await show(HomePage);
      http.expectOne('/health/live').error(new ProgressEvent('error'));
      await stable();
      expect(text()).toContain('Pingra cannot be reached');
      element().querySelector('button')!.click();
      await stable();
      http.expectOne('/health/live').flush({ status: 'Healthy', totalDurationMs: 0, checks: [] });
    });
  });

  describe('confirm dialog', () => {
    async function dialog(typeToConfirm?: string): Promise<HTMLButtonElement> {
      TestBed.configureTestingModule({
        providers: [
          { provide: MAT_DIALOG_DATA, useValue: { title: 'T', message: 'M', action: 'Do it', typeToConfirm } },
          { provide: MatDialogRef, useValue: { close: () => undefined } },
        ],
      });
      fixture = TestBed.createComponent(ConfirmDialog);
      await stable();
      return [...element().querySelectorAll('button')].find((b) => b.textContent!.trim() === 'Do it')!;
    }

    it('needs the exact text when it asks for one', async () => {
      const action = await dialog('Acme');
      const input = element().querySelector('input')!;
      for (const [value, enabled] of [['', false], ['acme', false], ['Acme ', false], ['Acme', true]] as const) {
        input.value = value;
        input.dispatchEvent(new Event('input'));
        await stable();
        expect(action.disabled).toBe(!enabled);
      }
    });

    it('is ready at once otherwise', async () => expect((await dialog()).disabled).toBe(false));
  });
});
