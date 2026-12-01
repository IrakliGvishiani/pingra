import { HttpClient } from '@angular/common/http';
import { Injectable, InjectionToken, inject } from '@angular/core';
import { Observable, catchError, throwError } from 'rxjs';
import { ApiError } from './api-error';

export interface RequestOptions {
  readonly query?: Readonly<Record<string, string | number>>;
  readonly headers?: Readonly<Record<string, string>>;
}

/** HTTP boundary of the application. Paths are relative to /api/v1, failures are always an ApiError. */
export interface ApiClient {
  get<T>(path: string, options?: RequestOptions): Observable<T>;
  post<T>(path: string, body: unknown, options?: RequestOptions): Observable<T>;
  put<T>(path: string, body: unknown): Observable<T>;
  patch<T>(path: string, body: unknown): Observable<T>;
  delete<T>(path: string): Observable<T>;
}

/** Same origin only: the dev server (or the proxy in production) forwards /api to the API. */
export const API_BASE = '/api/v1';

@Injectable({ providedIn: 'root' })
export class HttpApiClient implements ApiClient {
  private readonly http = inject(HttpClient);

  get<T>(path: string, options?: RequestOptions): Observable<T> {
    return this.run(this.http.get<T>(API_BASE + path, { params: { ...options?.query }, headers: { ...options?.headers } }));
  }

  post<T>(path: string, body: unknown, options?: RequestOptions): Observable<T> {
    return this.run(
      this.http.post<T>(API_BASE + path, body, { params: { ...options?.query }, headers: { ...options?.headers } }),
    );
  }

  put<T>(path: string, body: unknown): Observable<T> {
    return this.run(this.http.put<T>(API_BASE + path, body));
  }

  patch<T>(path: string, body: unknown): Observable<T> {
    return this.run(this.http.patch<T>(API_BASE + path, body));
  }

  delete<T>(path: string): Observable<T> {
    return this.run(this.http.delete<T>(API_BASE + path));
  }

  private run<T>(request: Observable<T>): Observable<T> {
    return request.pipe(catchError((error: unknown) => throwError(() => ApiError.from(error))));
  }
}

export const API_CLIENT = new InjectionToken<ApiClient>('ApiClient', {
  providedIn: 'root',
  factory: () => inject(HttpApiClient),
});
