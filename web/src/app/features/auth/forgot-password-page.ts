import { Component, inject, signal } from '@angular/core';
import { NonNullableFormBuilder, ReactiveFormsModule, Validators } from '@angular/forms';
import { MatButton } from '@angular/material/button';
import { MatFormFieldModule } from '@angular/material/form-field';
import { MatInput } from '@angular/material/input';
import { RouterLink } from '@angular/router';
import { AccountApi } from '../../core/api/account-api';
import { FormError } from '../../core/ui/form-error';
import { Submission } from '../../core/ui/submission';
import { CheckInbox } from './check-inbox';

@Component({
  imports: [ReactiveFormsModule, MatFormFieldModule, MatInput, MatButton, RouterLink, FormError, CheckInbox],
  template: `
    @if (sent()) {
      <app-check-inbox text="If there is an account with this address, we sent a link to reset the password. It is valid for one hour." />
    } @else {
      <h1>Forgot your password?</h1>
      <form [formGroup]="form" (ngSubmit)="submit()" novalidate>
        <app-form-error [error]="submission.error()" />
        <mat-form-field>
          <mat-label>Email</mat-label>
          <input matInput type="email" formControlName="email" autocomplete="username" />
          <mat-error><app-form-error [control]="form.controls.email" /></mat-error>
        </mat-form-field>
        <button matButton="filled" type="submit" [disabled]="submission.busy()">Send reset link</button>
      </form>
    }
    <p class="links"><a routerLink="/auth/login">Back to sign in</a></p>
  `,
})
export class ForgotPasswordPage {
  private readonly accounts = inject(AccountApi);

  protected readonly form = inject(NonNullableFormBuilder).group({ email: ['', [Validators.required, Validators.email]] });
  protected readonly submission = new Submission(this.form);
  protected readonly sent = signal(false);

  protected async submit(): Promise<void> {
    if (await this.submission.run(() => this.accounts.forgotPassword(this.form.getRawValue().email))) {
      this.sent.set(true);
    }
  }
}
