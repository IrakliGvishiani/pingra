import { signal } from '@angular/core';
import { FormGroup } from '@angular/forms';
import { Observable, firstValueFrom } from 'rxjs';
import { ApiError } from '../api/api-error';
import { applyFieldErrors } from './form-error';

/** One form submit: validates, prevents double submits, and distributes the errors of the API. */
export class Submission {
  private readonly running = signal(false);
  private readonly failure = signal<ApiError | null>(null);

  readonly busy = this.running.asReadonly();
  readonly error = this.failure.asReadonly();

  constructor(private readonly form: FormGroup) {}

  /** The result, or null when the form is invalid or the request failed. */
  async run<T>(request: () => Observable<T>): Promise<{ value: T } | null> {
    this.form.markAllAsTouched();
    this.failure.set(null);
    if (this.form.invalid || this.running()) {
      return null;
    }

    this.running.set(true);
    try {
      return { value: await firstValueFrom(request(), { defaultValue: null as T }) };
    } catch (cause) {
      const error = ApiError.from(cause);
      applyFieldErrors(this.form, error);
      this.failure.set(error);
      return null;
    } finally {
      this.running.set(false);
    }
  }
}
