import { computed, signal } from '@angular/core';
import { Observable, firstValueFrom } from 'rxjs';
import { ApiError } from '../api/api-error';

type State<T> = { kind: 'loading' } | { kind: 'ready'; value: T } | { kind: 'error'; error: ApiError };

/** Loading, value or error of one request. Answers of superseded requests are ignored. */
export class Loadable<T> {
  private readonly state = signal<State<T>>({ kind: 'loading' });
  private latest = 0;

  readonly loading = computed(() => this.state().kind === 'loading');
  readonly value = computed(() => {
    const state = this.state();
    return state.kind === 'ready' ? state.value : null;
  });
  readonly error = computed(() => {
    const state = this.state();
    return state.kind === 'error' ? state.error : null;
  });

  /** With `keep`, the current value stays visible until the new one arrives. */
  async load(source: Observable<T>, keep = false): Promise<ApiError | null> {
    const request = ++this.latest;
    if (!keep) {
      this.state.set({ kind: 'loading' });
    }

    try {
      const value = await firstValueFrom(source);
      if (request === this.latest) {
        this.state.set({ kind: 'ready', value });
      }
      return null;
    } catch (cause) {
      const error = ApiError.from(cause);
      if (request === this.latest) {
        this.state.set({ kind: 'error', error });
      }
      return error;
    }
  }

  /** Replaces the value when the request succeeds, and keeps everything as it is when it does not. */
  async refresh(source: Observable<T>): Promise<ApiError | null> {
    const request = ++this.latest;
    try {
      const value = await firstValueFrom(source);
      if (request === this.latest) {
        this.state.set({ kind: 'ready', value });
      }
      return null;
    } catch (cause) {
      return ApiError.from(cause);
    }
  }
}
