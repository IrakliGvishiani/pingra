import { Component, inject, input, output, viewChild } from '@angular/core';
import { AbstractControl, FormGroupDirective, NonNullableFormBuilder, ReactiveFormsModule, ValidationErrors, Validators } from '@angular/forms';
import { MatButton } from '@angular/material/button';
import { MatCheckbox } from '@angular/material/checkbox';
import { MatFormFieldModule } from '@angular/material/form-field';
import { MatInput } from '@angular/material/input';
import { ApiError } from '../../core/api/api-error';
import { API_KEY_SCOPES, ApiKeyScope } from '../../core/api/models';
import { FormError } from '../../core/ui/form-error';

/** What the form asks for; the page turns the expiry into a time. */
export interface ApiKeyRequest {
  readonly name: string;
  readonly scopes: readonly ApiKeyScope[];
  readonly expiresInDays: number | null;
}

const SCOPE_TEXTS: Readonly<Record<ApiKeyScope, string>> = {
  'monitors:read': 'List and read monitors',
  'monitors:write': 'Create, change, pause, resume, check and delete monitors',
  'results:read': 'Read results, statistics and charts',
  'incidents:read': 'Read incidents',
};

function atLeastOne(group: AbstractControl): ValidationErrors | null {
  return Object.values(group.value as Record<string, boolean>).some((v) => v) ? null : { noScope: true };
}

/** Name, scopes and expiry of a new key. Presentational: the page sends it and shows the key. */
@Component({
  selector: 'app-api-key-form',
  imports: [ReactiveFormsModule, MatFormFieldModule, MatInput, MatCheckbox, MatButton, FormError],
  template: `
    <form [formGroup]="form" (ngSubmit)="submit()" novalidate aria-label="Create an API key">
      <app-form-error [error]="error()" />
      <mat-form-field class="wide">
        <mat-label>Name</mat-label>
        <input matInput formControlName="name" autocomplete="off" maxlength="60" />
        <mat-hint>Where the key is used, for example "CI pipeline".</mat-hint>
        <mat-error><app-form-error [control]="form.controls.name" /></mat-error>
      </mat-form-field>

      <fieldset formGroupName="scopes" aria-describedby="scopes-error">
        <legend>Scopes</legend>
        @for (scope of scopes; track scope) {
          <mat-checkbox [formControlName]="scope" [attr.data-scope]="scope">
            <code>{{ scope }}</code> {{ texts[scope] }}
          </mat-checkbox>
        }
        @if (form.controls.scopes.touched && form.controls.scopes.invalid) {
          <p id="scopes-error" class="error">Choose at least one scope.</p>
        }
      </fieldset>

      <mat-form-field>
        <mat-label>Expires</mat-label>
        <select matNativeControl formControlName="expiry">
          <option value="">Never</option>
          <option value="30">In 30 days</option>
          <option value="90">In 90 days</option>
          <option value="365">In one year</option>
        </select>
      </mat-form-field>

      <button matButton="filled" type="submit" [disabled]="busy()">Create key</button>
    </form>
  `,
  styles: `
    fieldset {
      display: flex;
      flex-direction: column;
      gap: 0.25rem;
      margin: 0 0 1rem;
      border: 1px solid var(--mat-sys-outline-variant);
      border-radius: 0.5rem;
    }
    .error {
      color: var(--mat-sys-error);
    }
  `,
})
export class ApiKeyForm {
  readonly busy = input(false);
  readonly error = input<ApiError | null>(null);
  readonly requested = output<ApiKeyRequest>();

  private readonly view = viewChild.required(FormGroupDirective);
  private readonly builder = inject(NonNullableFormBuilder);

  protected readonly scopes = API_KEY_SCOPES;
  protected readonly texts = SCOPE_TEXTS;
  protected readonly form = this.builder.group({
    name: ['', [Validators.required, Validators.maxLength(60)]],
    scopes: this.builder.group(
      Object.fromEntries(API_KEY_SCOPES.map((s) => [s, false])) as Record<ApiKeyScope, boolean>,
      { validators: atLeastOne },
    ),
    expiry: [''],
  });

  /** After the key was created. Not form.reset(): the view would stay "submitted" and show empty fields as errors. */
  clear(): void {
    this.view().resetForm();
  }

  protected submit(): void {
    this.form.markAllAsTouched();
    const { name, scopes, expiry } = this.form.getRawValue();
    if (this.form.invalid || name.trim() === '') {
      if (name.trim() === '') {
        this.form.controls.name.setValue('');
      }
      return;
    }

    this.requested.emit({
      name: name.trim(),
      scopes: API_KEY_SCOPES.filter((s) => scopes[s]),
      expiresInDays: expiry === '' ? null : Number(expiry),
    });
  }
}
