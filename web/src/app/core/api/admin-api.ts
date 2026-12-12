import { Injectable, inject } from '@angular/core';
import { Observable } from 'rxjs';
import { API_CLIENT } from './api-client';
import { Page, PlanLimitsDto, PlatformOrganizationDto } from './models';

/** The endpoints of the platform admin. The API checks the flag in the database on every call. */
@Injectable({ providedIn: 'root' })
export class AdminApi {
  private readonly api = inject(API_CLIENT);

  organizations(page: number, pageSize: number): Observable<Page<PlatformOrganizationDto>> {
    return this.api.get('/admin/organizations', { query: { page, pageSize } });
  }

  plans(): Observable<readonly PlanLimitsDto[]> {
    return this.api.get('/admin/plans');
  }

  changePlan(organizationId: string, plan: string): Observable<PlatformOrganizationDto> {
    return this.api.patch(`/admin/organizations/${organizationId}/plan`, { plan });
  }
}
