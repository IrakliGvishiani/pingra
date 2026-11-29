import { signal } from '@angular/core';
import { FormGroup } from '@angular/forms';
import { Observable, firstValueFrom } from 'rxjs';
import { ApiError } from '../api/api-error';
import { applyFieldErrors } from './form-error';

/** One submit of a form, or of an action without a form: no double submits, and errors go where they belong. */
export class Submission {
  private readonly running = signal(false);
  private readonly failure = signal<ApiError | null>(null);

  readonly busy = this.running.asReadonly();
  readonly error = this.failure.asReadonly();

  constructor(
    private readonly form: FormGroup | null = null,
    /** Runs while the submission is still busy. */
    private readonly onError: (error: ApiError) => void | Promise<void> = () => undefined,
  ) {}

  /** The result, or null when the form is invalid or the request failed. */
  async run<T>(request: () => Observable<T>): Promise<{ value: T } | null> {
    this.form?.markAllAsTouched();
    this.failure.set(null);
    if (this.form?.invalid || this.running()) {
      return null;
    }

    this.running.set(true);
    try {
      return { value: await firstValueFrom(request(), { defaultValue: null as T }) };
    } catch (cause) {
      const error = ApiError.from(cause);
      if (this.form) {
        applyFieldErrors(this.form, error);
      }
      this.failure.set(error);
      await this.onError(error);
      return null;
    } finally {
      this.running.set(false);
    }
  }
}
