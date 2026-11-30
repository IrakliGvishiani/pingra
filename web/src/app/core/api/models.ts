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

export type MonitorState = 'Unknown' | 'Up' | 'Down';
export type MonitorMethod = 'GET' | 'HEAD' | 'POST';

/** The value of a secret header is always null. */
export interface MonitorHeaderDto {
  readonly name: string;
  readonly isSecret: boolean;
  readonly hasValue: boolean;
  readonly value: string | null;
}

export interface MonitorDto {
  readonly id: string;
  readonly name: string;
  readonly url: string;
  readonly method: MonitorMethod;
  readonly headers: readonly MonitorHeaderDto[];
  readonly body: string | null;
  readonly expectedStatus: string;
  readonly maxResponseMs: number | null;
  readonly bodyContains: string | null;
  readonly intervalSeconds: number;
  readonly timeoutSeconds: number;
  readonly failureThreshold: number;
  readonly recoveryThreshold: number;
  readonly isPaused: boolean;
  readonly state: MonitorState;
  readonly lastCheckedAt: string | null;
  readonly lastStatusCode: number | null;
  readonly lastResponseMs: number | null;
  readonly lastErrorType: string | null;
  readonly createdAt: string;
  readonly updatedAt: string;
}

export interface MonitorListItemDto {
  readonly id: string;
  readonly name: string;
  readonly url: string;
  readonly method: MonitorMethod;
  readonly state: MonitorState;
  readonly isPaused: boolean;
  readonly intervalSeconds: number;
  readonly lastCheckedAt: string | null;
  readonly lastStatusCode: number | null;
  readonly lastResponseMs: number | null;
  readonly lastErrorType: string | null;
}

/** Counts of all monitors of the organization, regardless of filters. */
export interface MonitorSummaryDto {
  readonly limit: number;
  readonly total: number;
  readonly paused: number;
  readonly unknown: number;
  readonly up: number;
  readonly down: number;
}

export interface MonitorListDto extends Page<MonitorListItemDto> {
  readonly summary: MonitorSummaryDto;
}

/** A secret header without a value keeps the stored one. */
export interface MonitorHeaderInput {
  readonly name: string;
  readonly value: string | null;
  readonly isSecret: boolean;
}

export interface MonitorInput {
  readonly name: string;
  readonly url: string;
  readonly method: MonitorMethod;
  readonly headers: readonly MonitorHeaderInput[];
  readonly body: string | null;
  readonly expectedStatus: string;
  readonly maxResponseMs: number | null;
  readonly bodyContains: string | null;
  readonly intervalSeconds: number;
  readonly timeoutSeconds: number | null;
  readonly failureThreshold: number | null;
  readonly recoveryThreshold: number | null;
}

export interface CheckResultDto {
  readonly id: number;
  readonly checkedAt: string;
  readonly success: boolean;
  readonly statusCode: number | null;
  readonly responseMs: number | null;
  readonly errorType: string | null;
  readonly errorMessage: string | null;
}

export type StatsRange = '1h' | '24h';

/** Everything after failures is null when there is nothing to calculate from. */
export interface MonitorStatsDto {
  readonly range: string;
  readonly from: string;
  readonly to: string;
  readonly total: number;
  readonly failures: number;
  readonly uptimePercent: number | null;
  readonly averageMs: number | null;
  readonly minMs: number | null;
  readonly maxMs: number | null;
  readonly p95Ms: number | null;
}
