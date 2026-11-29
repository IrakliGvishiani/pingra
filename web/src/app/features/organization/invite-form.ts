import { Component, computed, inject, input, output } from '@angular/core';
import { FormGroupDirective, NonNullableFormBuilder, ReactiveFormsModule, Validators } from '@angular/forms';
import { MatButton } from '@angular/material/button';
import { MatFormFieldModule } from '@angular/material/form-field';
import { MatInput } from '@angular/material/input';
import { MatSelectModule } from '@angular/material/select';
import { InvitationDto, Role } from '../../core/api/models';
import { OrganizationApi } from '../../core/api/organization-api';
import { invitableRoles } from '../../core/organizations/permissions';
import { FormError } from '../../core/ui/form-error';
import { Submission } from '../../core/ui/submission';
import { ApiError } from '../../core/api/api-error';

@Component({
  selector: 'app-invite-form',
  imports: [ReactiveFormsModule, MatFormFieldModule, MatInput, MatSelectModule, MatButton, FormError],
  template: `
    <form [formGroup]="form" (ngSubmit)="submit(view)" #view="ngForm" novalidate aria-label="Invite someone">
      <app-form-error [error]="submission.error()" />
      <div class="inline">
        <mat-form-field>
          <mat-label>Email</mat-label>
          <input matInput type="email" formControlName="email" autocomplete="off" />
          <mat-error><app-form-error [control]="form.controls.email" /></mat-error>
        </mat-form-field>
        <mat-form-field>
          <mat-label>Role</mat-label>
          <mat-select formControlName="role">
            @for (role of roles(); track role) {
              <mat-option [value]="role">{{ role }}</mat-option>
            }
          </mat-select>
          <mat-error><app-form-error [control]="form.controls.role" /></mat-error>
        </mat-form-field>
        <button matButton="filled" type="submit" [disabled]="submission.busy()">Invite</button>
      </div>
    </form>
  `,
})
export class InviteForm {
  private readonly api = inject(OrganizationApi);

  readonly organizationId = input.required<string>();
  readonly role = input.required<Role | null>();
  readonly invited = output<InvitationDto>();
  readonly refused = output<ApiError>();

  protected readonly roles = computed(() => invitableRoles(this.role()));
  protected readonly form = inject(NonNullableFormBuilder).group({
    email: ['', [Validators.required, Validators.email]],
    role: ['Member' as Role, Validators.required],
  });
  protected readonly submission = new Submission(this.form);

  protected async submit(view: FormGroupDirective): Promise<void> {
    const { email, role } = this.form.getRawValue();
    const result = await this.submission.run(() => this.api.invite(this.organizationId(), email, role));
    if (result) {
      // Not form.reset(): the view would stay "submitted" and show the empty field as an error.
      view.resetForm();
      this.invited.emit(result.value);
      return;
    }

    const error = this.submission.error();
    if (error && (error.status === 403 || error.status === 404)) {
      this.refused.emit(error);
    }
  }
}
