import { Injectable, inject } from '@angular/core';
import { Observable } from 'rxjs';
import { API_CLIENT } from './api-client';
import { IncidentDto, IncidentListItemDto, IncidentStatus, Page } from './models';

export interface IncidentQuery {
  readonly page: number;
  readonly pageSize: number;
  readonly status?: IncidentStatus | null;
  readonly monitorId?: string | null;
}

@Injectable({ providedIn: 'root' })
export class IncidentApi {
  private readonly api = inject(API_CLIENT);

  /** The newest first. */
  list(organizationId: string, { page, pageSize, status, monitorId }: IncidentQuery): Observable<Page<IncidentListItemDto>> {
    return this.api.get(this.path(organizationId), {
      query: { page, pageSize, ...(status ? { status } : {}), ...(monitorId ? { monitorId } : {}) },
    });
  }

  get(organizationId: string, id: string): Observable<IncidentDto> {
    return this.api.get(`${this.path(organizationId)}/${encodeURIComponent(id)}`);
  }

  private path(organizationId: string): string {
    return `/organizations/${encodeURIComponent(organizationId)}/incidents`;
  }
}
