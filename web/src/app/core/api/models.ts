/** DTOs of the API, exactly as it sends them. */

export interface SessionDto {
  readonly accessToken: string;
  readonly tokenType: string;
  readonly expiresIn: number;
}

export interface ProfileDto {
  readonly id: string;
  readonly email: string;
  readonly displayName: string;
  readonly isPlatformAdmin: boolean;
}

export type Role = 'Owner' | 'Admin' | 'Member' | 'Viewer';

export interface PlanDto {
  readonly name: string;
  readonly maxMonitors: number;
  readonly minIntervalSeconds: number;
  readonly rawRetentionDays: number;
  readonly maxChannels: number;
  readonly maxApiKeys: number;
  readonly maxStatusPages: number;
}

export interface OrganizationDto {
  readonly id: string;
  readonly name: string;
  readonly slug: string;
  readonly role: Role;
  readonly plan: PlanDto;
  readonly createdAt: string;
}

export interface OrganizationSummaryDto {
  readonly id: string;
  readonly name: string;
  readonly slug: string;
  readonly role: Role;
  readonly planName: string;
  readonly createdAt: string;
}

export interface MemberDto {
  readonly userId: string;
  readonly email: string;
  readonly displayName: string;
  readonly role: Role;
  readonly joinedAt: string;
}

export interface InvitationDto {
  readonly id: string;
  readonly email: string;
  readonly role: Role;
  readonly status: 'Pending' | 'Expired';
  readonly invitedBy: string;
  readonly createdAt: string;
  readonly expiresAt: string;
}

export interface InvitationPreviewDto {
  readonly organizationName: string;
  readonly role: Role;
  readonly email: string;
  readonly status: 'Pending' | 'Expired' | 'Accepted' | 'Revoked';
}

export interface Page<T> {
  readonly items: readonly T[];
  readonly page: number;
  readonly pageSize: number;
  readonly totalCount: number;
}
