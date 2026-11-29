import { Component, computed, inject, input, signal } from '@angular/core';
import { NonNullableFormBuilder, ReactiveFormsModule, Validators } from '@angular/forms';
import { MatButton } from '@angular/material/button';
import { MatFormFieldModule } from '@angular/material/form-field';
import { MatInput } from '@angular/material/input';
import { Router, RouterLink } from '@angular/router';
import { AccountApi } from '../../core/api/account-api';
import { AuthService } from '../../core/auth/auth.service';
import { safeReturnUrl } from '../../core/auth/return-url';
import { PendingInvitation } from '../../core/invitations/pending-invitation';
import { FormError } from '../../core/ui/form-error';
import { Submission } from '../../core/ui/submission';
import { ToastService } from '../../core/ui/toast.service';

@Component({
  imports: [ReactiveFormsModule, MatFormFieldModule, MatInput, MatButton, RouterLink, FormError],
  template: `
    <h1>Sign in</h1>
    @if (invitation.token()) {
      <p>Sign in with the invited address to continue with your invitation.</p>
    }
    <form [formGroup]="form" (ngSubmit)="submit()" novalidate>
      <app-form-error [error]="submission.error()" />
      @if (unconfirmed()) {
        <button matButton type="button" data-testid="resend" (click)="resend()" [disabled]="resent()">
          {{ resent() ? 'Check your inbox' : 'Send a new confirmation link' }}
        </button>
      }
      <mat-form-field>
        <mat-label>Email</mat-label>
        <input matInput type="email" formControlName="email" autocomplete="username" />
        <mat-error><app-form-error [control]="form.controls.email" /></mat-error>
      </mat-form-field>
      <mat-form-field>
        <mat-label>Password</mat-label>
        <input matInput type="password" formControlName="password" autocomplete="current-password" />
        <mat-error><app-form-error [control]="form.controls.password" /></mat-error>
      </mat-form-field>
      <button matButton="filled" type="submit" [disabled]="submission.busy()">Sign in</button>
    </form>
    <p class="links">
      <a routerLink="/auth/register" queryParamsHandling="preserve">Create an account</a>
      <a routerLink="/auth/forgot-password">Forgot password?</a>
    </p>
  `,
})
export class LoginPage {
  private readonly auth = inject(AuthService);
  private readonly accounts = inject(AccountApi);
  private readonly router = inject(Router);
  private readonly toast = inject(ToastService);
  protected readonly invitation = inject(PendingInvitation);

  readonly returnUrl = input<string>();

  protected readonly form = inject(NonNullableFormBuilder).group({
    email: ['', Validators.required],
    password: ['', Validators.required],
  });
  protected readonly submission = new Submission(this.form);
  protected readonly unconfirmed = computed(() => this.submission.error()?.code === 'email_not_confirmed');
  protected readonly resent = signal(false);

  protected async submit(): Promise<void> {
    this.resent.set(false);
    const { email, password } = this.form.getRawValue();
    if (await this.submission.run(() => this.auth.login(email, password))) {
      await this.router.navigateByUrl(this.invitation.token() ? '/invitations/accept' : safeReturnUrl(this.returnUrl()));
    }
  }

  protected resend(): void {
    this.accounts.resendConfirmation(this.form.controls.email.value).subscribe({
      next: () => this.resent.set(true),
      error: () => this.toast.show('The email could not be requested. Please try again.'),
    });
  }
}
