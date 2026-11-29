import { Component, inject, signal } from '@angular/core';
import { toSignal } from '@angular/core/rxjs-interop';
import { NonNullableFormBuilder, ReactiveFormsModule, Validators } from '@angular/forms';
import { MatButton } from '@angular/material/button';
import { MatFormFieldModule } from '@angular/material/form-field';
import { MatInput } from '@angular/material/input';
import { RouterLink } from '@angular/router';
import { AccountApi } from '../../core/api/account-api';
import { FormError } from '../../core/ui/form-error';
import { PasswordRules } from '../../core/ui/password-rules';
import { Submission } from '../../core/ui/submission';
import { CheckInbox } from './check-inbox';

@Component({
  imports: [ReactiveFormsModule, MatFormFieldModule, MatInput, MatButton, RouterLink, FormError, PasswordRules, CheckInbox],
  template: `
    @if (sent()) {
      <app-check-inbox
        text="If this address can be registered, we sent you a confirmation link. It is valid for 24 hours."
      />
    } @else {
      <h1>Create your account</h1>
      <form [formGroup]="form" (ngSubmit)="submit()" novalidate>
        <app-form-error [error]="submission.error()" />
        <mat-form-field>
          <mat-label>Name</mat-label>
          <input matInput formControlName="displayName" autocomplete="name" />
          <mat-error><app-form-error [control]="form.controls.displayName" /></mat-error>
        </mat-form-field>
        <mat-form-field>
          <mat-label>Email</mat-label>
          <input matInput type="email" formControlName="email" autocomplete="username" />
          <mat-error><app-form-error [control]="form.controls.email" /></mat-error>
        </mat-form-field>
        <mat-form-field>
          <mat-label>Password</mat-label>
          <input matInput type="password" formControlName="password" autocomplete="new-password" />
          <mat-error><app-form-error [control]="form.controls.password" /></mat-error>
        </mat-form-field>
        <app-password-rules [password]="password()" />
        <button matButton="filled" type="submit" [disabled]="submission.busy()">Create account</button>
      </form>
    }
    <p class="links"><a routerLink="/auth/login" queryParamsHandling="preserve">Back to sign in</a></p>
  `,
})
export class RegisterPage {
  private readonly accounts = inject(AccountApi);

  protected readonly form = inject(NonNullableFormBuilder).group({
    displayName: ['', [Validators.required, Validators.maxLength(100)]],
    email: ['', [Validators.required, Validators.email]],
    password: ['', Validators.required],
  });
  protected readonly password = toSignal(this.form.controls.password.valueChanges, { initialValue: '' });
  protected readonly submission = new Submission(this.form);
  protected readonly sent = signal(false);

  protected async submit(): Promise<void> {
    const { email, password, displayName } = this.form.getRawValue();
    if (await this.submission.run(() => this.accounts.register(email, password, displayName))) {
      this.sent.set(true);
    }
  }
}
