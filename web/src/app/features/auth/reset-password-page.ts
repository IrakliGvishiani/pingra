import { Component, inject, signal } from '@angular/core';
import { takeUntilDestroyed, toSignal } from '@angular/core/rxjs-interop';
import { NonNullableFormBuilder, ReactiveFormsModule, Validators } from '@angular/forms';
import { MatButton } from '@angular/material/button';
import { MatFormFieldModule } from '@angular/material/form-field';
import { MatInput } from '@angular/material/input';
import { ActivatedRoute, Router, RouterLink } from '@angular/router';
import { AccountApi } from '../../core/api/account-api';
import { LinkToken } from '../../core/auth/link-token';
import { FormError } from '../../core/ui/form-error';
import { PasswordRules } from '../../core/ui/password-rules';
import { Submission } from '../../core/ui/submission';
import { ToastService } from '../../core/ui/toast.service';

@Component({
  imports: [ReactiveFormsModule, MatFormFieldModule, MatInput, MatButton, RouterLink, FormError, PasswordRules],
  template: `
    <h1>Choose a new password</h1>
    @if (token()) {
      <form [formGroup]="form" (ngSubmit)="submit()" novalidate>
        <app-form-error [error]="submission.error()" />
        <mat-form-field>
          <mat-label>New password</mat-label>
          <input matInput type="password" formControlName="newPassword" autocomplete="new-password" />
          <mat-error><app-form-error [control]="form.controls.newPassword" /></mat-error>
        </mat-form-field>
        <app-password-rules [password]="password()" />
        <p>You will be signed out on all devices.</p>
        <button matButton="filled" type="submit" [disabled]="submission.busy()">Set password</button>
      </form>
    } @else {
      <p role="alert">This link is incomplete or was already opened. Open it again from the email, or request a new one.</p>
    }
    <p class="links"><a routerLink="/auth/forgot-password">Request a new link</a></p>
  `,
})
export class ResetPasswordPage {
  private readonly accounts = inject(AccountApi);
  private readonly router = inject(Router);
  private readonly toast = inject(ToastService);
  private readonly link = inject(LinkToken);

  protected readonly token = signal<string | null>(null);
  protected readonly form = inject(NonNullableFormBuilder).group({ newPassword: ['', Validators.required] });
  protected readonly password = toSignal(this.form.controls.newPassword.valueChanges, { initialValue: '' });
  protected readonly submission = new Submission(this.form);

  constructor() {
    inject(ActivatedRoute)
      .fragment.pipe(takeUntilDestroyed())
      .subscribe(() => {
        this.link.capture();
        const token = this.link.take();
        if (token !== null) {
          this.token.set(token);
        }
      });
  }

  protected async submit(): Promise<void> {
    const token = this.token();
    if (token && (await this.submission.run(() => this.accounts.resetPassword(token, this.form.getRawValue().newPassword)))) {
      this.toast.show('Your password was changed. Please sign in.');
      await this.router.navigateByUrl('/auth/login');
    }
  }
}
