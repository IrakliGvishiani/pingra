import { Injectable, inject } from '@angular/core';
import { Observable } from 'rxjs';
import { API_CLIENT } from './api-client';
import { ChannelDto, ChannelInput, ChannelSecretDto, ChannelTestDto, MonitorChannelsDto, Page } from './models';

@Injectable({ providedIn: 'root' })
export class ChannelApi {
  private readonly api = inject(API_CLIENT);

  list(organizationId: string): Observable<Page<ChannelDto>> {
    return this.api.get(this.path(organizationId), { query: { page: 1, pageSize: 100 } });
  }

  create(organizationId: string, input: ChannelInput): Observable<ChannelSecretDto> {
    return this.api.post(this.path(organizationId), input);
  }

  update(organizationId: string, id: string, changes: Partial<ChannelInput>): Observable<ChannelDto> {
    return this.api.patch(this.path(organizationId, id), changes);
  }

  remove(organizationId: string, id: string): Observable<unknown> {
    return this.api.delete(this.path(organizationId, id));
  }

  test(organizationId: string, id: string): Observable<ChannelTestDto> {
    return this.api.post(`${this.path(organizationId, id)}/test`, {});
  }

  rotateSecret(organizationId: string, id: string): Observable<ChannelSecretDto> {
    return this.api.post(`${this.path(organizationId, id)}/rotate-secret`, {});
  }

  /** The channels that a monitor selected. */
  ofMonitor(organizationId: string, monitorId: string): Observable<MonitorChannelsDto> {
    return this.api.get(this.monitorPath(organizationId, monitorId));
  }

  selectForMonitor(organizationId: string, monitorId: string, channelIds: readonly string[]): Observable<MonitorChannelsDto> {
    return this.api.put(this.monitorPath(organizationId, monitorId), { channelIds });
  }

  private path(organizationId: string, id?: string): string {
    const base = `/organizations/${encodeURIComponent(organizationId)}/channels`;
    return id === undefined ? base : `${base}/${encodeURIComponent(id)}`;
  }

  private monitorPath(organizationId: string, monitorId: string): string {
    return `/organizations/${encodeURIComponent(organizationId)}/monitors/${encodeURIComponent(monitorId)}/channels`;
  }
}
