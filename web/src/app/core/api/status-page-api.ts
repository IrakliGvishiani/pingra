import { Injectable, inject } from '@angular/core';
import { Observable } from 'rxjs';
import { API_CLIENT } from './api-client';
import { StatusPageDto, StatusPageInput, StatusPageListItemDto } from './models';

/** The admin side of status pages. The public side is PublicStatusApi. */
@Injectable({ providedIn: 'root' })
export class StatusPageApi {
  private readonly api = inject(API_CLIENT);

  list(organizationId: string): Observable<readonly StatusPageListItemDto[]> {
    return this.api.get(this.path(organizationId));
  }

  get(organizationId: string, id: string): Observable<StatusPageDto> {
    return this.api.get(this.path(organizationId, id));
  }

  create(organizationId: string, input: StatusPageInput): Observable<StatusPageDto> {
    return this.api.post(this.path(organizationId), input);
  }

  update(organizationId: string, id: string, input: StatusPageInput): Observable<StatusPageDto> {
    return this.api.put(this.path(organizationId, id), input);
  }

  publish(organizationId: string, id: string): Observable<StatusPageDto> {
    return this.api.post(`${this.path(organizationId, id)}/publish`, {});
  }

  unpublish(organizationId: string, id: string): Observable<StatusPageDto> {
    return this.api.post(`${this.path(organizationId, id)}/unpublish`, {});
  }

  delete(organizationId: string, id: string): Observable<void> {
    return this.api.delete(this.path(organizationId, id));
  }

  private path(organizationId: string, id?: string): string {
    const base = `/organizations/${encodeURIComponent(organizationId)}/status-pages`;
    return id === undefined ? base : `${base}/${encodeURIComponent(id)}`;
  }
}
