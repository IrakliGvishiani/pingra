import { Injectable, inject } from '@angular/core';
import { Observable } from 'rxjs';
import { API_CLIENT } from './api-client';
import { CheckResultDto, MonitorDto, MonitorInput, MonitorListDto, MonitorState, ChartRange, MonitorChartDto, MonitorStatsDto, OrganizationChartDto, Page, StatsRange } from './models';

export interface MonitorQuery {
  readonly page: number;
  readonly pageSize: number;
  readonly state?: MonitorState | null;
  readonly isPaused?: boolean | null;
  readonly search?: string | null;
}

@Injectable({ providedIn: 'root' })
export class MonitorApi {
  private readonly api = inject(API_CLIENT);

  list(organizationId: string, query: MonitorQuery): Observable<MonitorListDto> {
    const { page, pageSize, state, isPaused, search } = query;
    return this.api.get(this.path(organizationId), {
      query: {
        page,
        pageSize,
        ...(state ? { state } : {}),
        ...(typeof isPaused === 'boolean' ? { isPaused: String(isPaused) } : {}),
        ...(search ? { search } : {}),
      },
    });
  }

  get(organizationId: string, id: string): Observable<MonitorDto> {
    return this.api.get(this.path(organizationId, id));
  }

  create(organizationId: string, input: MonitorInput): Observable<MonitorDto> {
    return this.api.post(this.path(organizationId), input);
  }

  update(organizationId: string, id: string, changes: Partial<MonitorInput>): Observable<MonitorDto> {
    return this.api.patch(this.path(organizationId, id), changes);
  }

  pause(organizationId: string, id: string): Observable<MonitorDto> {
    return this.api.post(`${this.path(organizationId, id)}/pause`, {});
  }

  resume(organizationId: string, id: string): Observable<MonitorDto> {
    return this.api.post(`${this.path(organizationId, id)}/resume`, {});
  }

  remove(organizationId: string, id: string): Observable<unknown> {
    return this.api.delete(this.path(organizationId, id));
  }

  checkNow(organizationId: string, id: string): Observable<MonitorDto> {
    return this.api.post(`${this.path(organizationId, id)}/check-now`, {});
  }

  /** The newest first. */
  results(organizationId: string, id: string, page: number, pageSize: number): Observable<Page<CheckResultDto>> {
    return this.api.get(`${this.path(organizationId, id)}/results`, { query: { page, pageSize } });
  }

  chart(organizationId: string, id: string, range: ChartRange): Observable<MonitorChartDto> {
    return this.api.get(`${this.path(organizationId, id)}/chart`, { query: { range } });
  }

  /** Uptime of all monitors of the organization, together and each. */
  chartSummary(organizationId: string, range: ChartRange): Observable<OrganizationChartDto> {
    return this.api.get(`/organizations/${encodeURIComponent(organizationId)}/chart-summary`, { query: { range } });
  }

  stats(organizationId: string, id: string, range: StatsRange): Observable<MonitorStatsDto> {
    return this.api.get(`${this.path(organizationId, id)}/stats`, { query: { range } });
  }

  private path(organizationId: string, id?: string): string {
    const monitors = `/organizations/${organizationId}/monitors`;
    return id === undefined ? monitors : `${monitors}/${id}`;
  }
}
