import { Injectable, inject } from '@angular/core';
import { Observable } from 'rxjs';
import { API_CLIENT } from './api-client';
import { Page } from './models';
import { CreateMonitorFromRequestInput, MonitorFromRequest, RequestRun, RequestRunListItem, RunRequestInput, RunResponse } from './request-models';

/** The request runner of an organization (Owners, Admins and Members). */
@Injectable({ providedIn: 'root' })
export class RequestApi {
  private readonly api = inject(API_CLIENT);

  /** Unsubscribing cancels the request: the browser aborts it, and the server stops the run. */
  run(organizationId: string, input: RunRequestInput): Observable<RunResponse> {
    return this.api.post(this.path(organizationId, '/run'), input);
  }

  history(organizationId: string, pageSize: number): Observable<Page<RequestRunListItem>> {
    return this.api.get(this.path(organizationId, '/history'), { query: { page: 1, pageSize } });
  }

  get(organizationId: string, id: string): Observable<RequestRun> {
    return this.api.get(this.path(organizationId, `/history/${encodeURIComponent(id)}`));
  }

  delete(organizationId: string, id: string): Observable<void> {
    return this.api.delete(this.path(organizationId, `/history/${encodeURIComponent(id)}`));
  }

  clear(organizationId: string): Observable<void> {
    return this.api.delete(this.path(organizationId, '/history'));
  }

  createMonitor(organizationId: string, input: CreateMonitorFromRequestInput): Observable<MonitorFromRequest> {
    return this.api.post(this.path(organizationId, '/monitor'), input);
  }

  private path(organizationId: string, rest: string): string {
    return `/organizations/${encodeURIComponent(organizationId)}/requests${rest}`;
  }
}
