import { Component, inject, signal } from '@angular/core';
import { toSignal } from '@angular/core/rxjs-interop';
import { FormGroupDirective, NonNullableFormBuilder, ReactiveFormsModule, Validators } from '@angular/forms';
import { MatButton } from '@angular/material/button';
import { MatFormFieldModule } from '@angular/material/form-field';
import { MatInput } from '@angular/material/input';
import { AccountApi } from '../../core/api/account-api';
import { ApiError } from '../../core/api/api-error';
import { errorMessage } from '../../core/api/error-messages';
import { ProfileDto } from '../../core/api/models';
import { AuthService } from '../../core/auth/auth.service';
import { ProfileStore } from '../../core/auth/profile.store';
import { ConfirmService } from '../../core/ui/confirm-dialog';
import { FormError } from '../../core/ui/form-error';
import { Loadable } from '../../core/ui/loadable';
import { PasswordRules } from '../../core/ui/password-rules';
import { StatePanel } from '../../core/ui/state-panel';
import { Submission } from '../../core/ui/submission';
import { ToastService } from '../../core/ui/toast.service';

@Component({
  imports: [ReactiveFormsModule, MatFormFieldModule, MatInput, MatButton, FormError, PasswordRules, StatePanel],
  template: `
    <h1>Profile</h1>
    <app-state-panel [loading]="profile.loading()" [error]="profile.error()" (retry)="load()">
      <section aria-labelledby="name">
        <h2 id="name">Your name</h2>
        <p>Signed in as {{ profile.value()?.email }}</p>
        <form class="narrow" [formGroup]="nameForm" (ngSubmit)="rename()" novalidate>
          <app-form-error [error]="nameSubmission.error()" />
          <mat-form-field>
            <mat-label>Name</mat-label>
            <input matInput formControlName="displayName" autocomplete="name" />
            <mat-error><app-form-error [control]="nameForm.controls.displayName" /></mat-error>
          </mat-form-field>
          <button matButton="filled" type="submit" [disabled]="nameSubmission.busy()">Save name</button>
        </form>
      </section>
    </app-state-panel>

    <section aria-labelledby="password">
      <h2 id="password">Change password</h2>
      <form class="narrow" [formGroup]="passwordForm" (ngSubmit)="changePassword(passwordView)" #passwordView="ngForm" novalidate>
        <app-form-error [error]="passwordSubmission.error()" />
        <mat-form-field>
          <mat-label>Current password</mat-label>
          <input matInput type="password" formControlName="currentPassword" autocomplete="current-password" />
          <mat-error><app-form-error [control]="passwordForm.controls.currentPassword" /></mat-error>
        </mat-form-field>
        <mat-form-field>
          <mat-label>New password</mat-label>
          <input matInput type="password" formControlName="newPassword" autocomplete="new-password" />
          <mat-error><app-form-error [control]="passwordForm.controls.newPassword" /></mat-error>
        </mat-form-field>
        <app-password-rules [password]="newPassword()" />
        <p>Your other sessions will be signed out.</p>
        <button matButton="filled" type="submit" [disabled]="passwordSubmission.busy()">Change password</button>
      </form>
    </section>

    <section aria-labelledby="sessions">
      <h2 id="sessions">Sessions</h2>
      <button matButton="outlined" type="button" [disabled]="busy()" (click)="signOutEverywhere()">
        Sign out everywhere
      </button>
    </section>
  `,
})
export class ProfilePage {
  private readonly accounts = inject(AccountApi);
  private readonly auth = inject(AuthService);
  private readonly store = inject(ProfileStore);
  private readonly confirm = inject(ConfirmService);
  private readonly toast = inject(ToastService);
  private readonly builder = inject(NonNullableFormBuilder);

  protected readonly profile = new Loadable<ProfileDto>();
  protected readonly busy = signal(false);

  protected readonly nameForm = this.builder.group({ displayName: ['', [Validators.required, Validators.maxLength(100)]] });
  protected readonly nameSubmission = new Submission(this.nameForm);

  protected readonly passwordForm = this.builder.group({
    currentPassword: ['', Validators.required],
    newPassword: ['', Validators.required],
  });
  protected readonly passwordSubmission = new Submission(this.passwordForm);
  protected readonly newPassword = toSignal(this.passwordForm.controls.newPassword.valueChanges, { initialValue: '' });

  constructor() {
    void this.load();
  }

  protected async load(): Promise<void> {
    await this.profile.load(this.store.load());
    this.nameForm.reset({ displayName: this.profile.value()?.displayName ?? '' });
  }

  protected async rename(): Promise<void> {
    if (await this.nameSubmission.run(() => this.store.rename(this.nameForm.getRawValue().displayName))) {
      this.toast.show('Your name was saved.');
    }
  }

  protected async changePassword(view: FormGroupDirective): Promise<void> {
    const { currentPassword, newPassword } = this.passwordForm.getRawValue();
    if (await this.passwordSubmission.run(() => this.accounts.changePassword(currentPassword, newPassword))) {
      view.resetForm();
      this.toast.show('Your password was changed. Other sessions are signed out.');
    }
  }

  protected async signOutEverywhere(): Promise<void> {
    const confirmed = await this.confirm.ask({
      title: 'Sign out everywhere?',
      message: 'All your sessions end, on every device and in every browser, including this one.',
      action: 'Sign out everywhere',
    });
    if (!confirmed) {
      return;
    }

    this.busy.set(true);
    await this.auth
      .logoutEverywhere()
      .catch((cause: unknown) => this.toast.show(errorMessage(ApiError.from(cause))));
    this.busy.set(false);
  }
}
