import { Injectable, inject } from '@angular/core';
import { Observable } from 'rxjs';
import { API_CLIENT } from './api-client';
import { ApiKeyDto, CreateApiKeyInput, CreatedApiKeyDto } from './models';

/** API keys of an organization (Owners and Admins). */
@Injectable({ providedIn: 'root' })
export class ApiKeyApi {
  private readonly api = inject(API_CLIENT);

  list(organizationId: string): Observable<readonly ApiKeyDto[]> {
    return this.api.get(this.path(organizationId));
  }

  create(organizationId: string, input: CreateApiKeyInput): Observable<CreatedApiKeyDto> {
    return this.api.post(this.path(organizationId), input);
  }

  revoke(organizationId: string, id: string): Observable<void> {
    return this.api.delete(this.path(organizationId, id));
  }

  private path(organizationId: string, id?: string): string {
    const base = `/organizations/${encodeURIComponent(organizationId)}/api-keys`;
    return id === undefined ? base : `${base}/${encodeURIComponent(id)}`;
  }
}
