import { Injectable, inject } from '@angular/core';
import { EMPTY, Observable, expand, reduce } from 'rxjs';
import { API_CLIENT } from './api-client';
import { InvitationDto, InvitationPreviewDto, MemberDto, OrganizationDto, OrganizationSummaryDto, Page, Role } from './models';

@Injectable({ providedIn: 'root' })
export class OrganizationApi {
  private readonly api = inject(API_CLIENT);

  list(): Observable<readonly OrganizationSummaryDto[]> {
    return this.all('/organizations');
  }

  create(name: string, slug: string): Observable<OrganizationDto> {
    return this.api.post('/organizations', { name, slug });
  }

  get(id: string): Observable<OrganizationDto> {
    return this.api.get(`/organizations/${id}`);
  }

  update(id: string, changes: { name?: string; slug?: string }): Observable<OrganizationDto> {
    return this.api.patch(`/organizations/${id}`, changes);
  }

  remove(id: string): Observable<unknown> {
    return this.api.delete(`/organizations/${id}`);
  }

  transferOwnership(id: string, userId: string): Observable<unknown> {
    return this.api.post(`/organizations/${id}/transfer-ownership`, { userId });
  }

  members(id: string): Observable<readonly MemberDto[]> {
    return this.all(`/organizations/${id}/members`);
  }

  changeRole(id: string, userId: string, role: Role): Observable<MemberDto> {
    return this.api.patch(`/organizations/${id}/members/${userId}`, { role });
  }

  removeMember(id: string, userId: string): Observable<unknown> {
    return this.api.delete(`/organizations/${id}/members/${userId}`);
  }

  leave(id: string): Observable<unknown> {
    return this.api.delete(`/organizations/${id}/members/me`);
  }

  invitations(id: string): Observable<readonly InvitationDto[]> {
    return this.all(`/organizations/${id}/invitations`);
  }

  invite(id: string, email: string, role: Role): Observable<InvitationDto> {
    return this.api.post(`/organizations/${id}/invitations`, { email, role });
  }

  revokeInvitation(id: string, invitationId: string): Observable<unknown> {
    return this.api.delete(`/organizations/${id}/invitations/${invitationId}`);
  }

  previewInvitation(token: string): Observable<InvitationPreviewDto> {
    return this.api.get('/invitations/preview', { query: { token } });
  }

  acceptInvitation(token: string): Observable<OrganizationDto> {
    return this.api.post('/invitations/accept', { token });
  }

  /** Reads every page. The lists of phase 1 are small, and the switcher needs all organizations. */
  private all<T>(path: string): Observable<readonly T[]> {
    const page = (number: number) => this.api.get<Page<T>>(path, { query: { page: number, pageSize: 100 } });
    return page(1).pipe(
      expand((p) => (p.items.length > 0 && p.page * p.pageSize < p.totalCount ? page(p.page + 1) : EMPTY)),
      reduce<Page<T>, readonly T[]>((items, p) => [...items, ...p.items], []),
    );
  }
}
