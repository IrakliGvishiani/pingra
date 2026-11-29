import { Component, effect, input, signal } from '@angular/core';
import { AbstractControl, FormGroup } from '@angular/forms';
import { ApiError } from '../api/api-error';
import { errorMessage, fieldMessage } from '../api/error-messages';

/** Validators of Angular, translated to the field codes of the API, so that both use the same texts. */
const VALIDATOR_CODES: Readonly<Record<string, string>> = {
  required: 'required',
  email: 'invalid_format',
  maxlength: 'too_long',
  pattern: 'invalid_format',
  mismatch: 'mismatch',
  min: 'out_of_range',
  max: 'out_of_range',
};

/** The message of one control (inside mat-error), or the general message of a failed submit. */
@Component({
  selector: 'app-form-error',
  template: `
    @if (text(); as message) {
      <span [attr.role]="control() ? null : 'alert'" [class.general]="!control()">{{ message }}</span>
    }
  `,
  styles: `
    .general {
      display: block;
      padding: 0.75rem 1rem;
      border-radius: 0.5rem;
      background: var(--mat-sys-error-container);
      color: var(--mat-sys-on-error-container);
    }
  `,
})
export class FormError {
  readonly control = input<AbstractControl | null>(null);
  readonly error = input<ApiError | null>(null);

  protected readonly text = signal<string | null>(null);

  constructor() {
    effect((onCleanup) => {
      const control = this.control();
      const error = this.error();
      if (control === null) {
        this.text.set(error && errorMessage(error));
        return;
      }

      const update = () => this.text.set(controlMessage(control));
      update();
      const subscription = control.events.subscribe(update);
      onCleanup(() => subscription.unsubscribe());
    });
  }
}

/** Puts the field codes of the API on the controls with the same name, also inside lists: headers[0].name. */
export function applyFieldErrors(form: FormGroup, error: ApiError): void {
  for (const [field, codes] of Object.entries(error.fields)) {
    const control = form.get(field.replace(/\[(\d+)\]/g, '.$1'));
    if (control && codes.length > 0) {
      control.setErrors({ api: codes });
      control.markAsTouched();
    }
  }
}

function controlMessage(control: AbstractControl): string | null {
  if (control.errors === null) {
    return null;
  }

  const api: unknown = control.errors['api'];
  if (Array.isArray(api)) {
    return api.map((code) => fieldMessage(String(code))).join(' ');
  }

  // Our own validators name the code of the API directly.
  const own: unknown = control.errors['field'];
  if (typeof own === 'string') {
    return fieldMessage(own);
  }

  return fieldMessage(VALIDATOR_CODES[Object.keys(control.errors)[0]] ?? '');
}
