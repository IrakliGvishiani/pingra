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

/** A plan with all its limits, as the platform admin sees it (docs/plans.md). */
export interface PlanLimitsDto extends PlanDto {
  readonly id: string;
  readonly apiRequestsPerMinute: number;
}

/** One row of the platform admin's list of all organizations. */
export interface PlatformOrganizationDto {
  readonly id: string;
  readonly name: string;
  readonly slug: string;
  readonly planId: string;
  readonly planName: string;
  readonly ownerEmail: string | null;
  readonly monitorCount: number;
  readonly createdAt: string;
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
  readonly openIncidentId: string | null;
  readonly needsSecretReentry: boolean;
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
  readonly openIncidentId: string | null;
  readonly needsSecretReentry: boolean;
}

/** Counts of all monitors of the organization, regardless of filters. */
export interface MonitorSummaryDto {
  readonly limit: number;
  readonly total: number;
  readonly paused: number;
  readonly unknown: number;
  readonly up: number;
  readonly down: number;
  readonly needsSecretReentry: number;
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

export type IncidentStatus = 'Open' | 'Resolved';

export interface IncidentListItemDto {
  readonly id: string;
  readonly monitorId: string;
  readonly monitorName: string;
  readonly status: IncidentStatus;
  readonly startedAt: string;
  readonly resolvedAt: string | null;
  readonly resolvedReason: string | null;
  readonly cause: string;
  readonly lastStatusCode: number | null;
  readonly failedChecks: number;
}

export type DeliveryStatus = 'Pending' | 'Sent' | 'Failed' | 'Dead';

/** The channel is null when it was deleted. `lastError` is a code. */
export interface DeliveryDto {
  readonly id: string;
  readonly channelId: string | null;
  readonly channelName: string | null;
  readonly channelType: string | null;
  readonly event: string;
  readonly status: DeliveryStatus;
  readonly attempts: number;
  readonly createdAt: string;
  readonly nextAttemptAt: string | null;
  readonly sentAt: string | null;
  readonly lastError: string | null;
}

export interface IncidentDto {
  readonly incident: IncidentListItemDto;
  readonly deliveries: readonly DeliveryDto[];
}

export type ChannelType = 'Email' | 'Webhook';
export type ChannelScope = 'AllMonitors' | 'Selected';

export interface ChannelTestDto {
  readonly id: string;
  readonly status: DeliveryStatus;
  readonly attempts: number;
  readonly requestedAt: string;
  readonly nextAttemptAt: string | null;
  readonly sentAt: string | null;
  readonly lastError: string | null;
}

/** The URL of a webhook is always masked, and the signing secret is never part of it. */
export interface ChannelDto {
  readonly id: string;
  readonly type: ChannelType;
  readonly name: string;
  readonly target: string;
  readonly isTargetMasked: boolean;
  readonly hasSecret: boolean;
  readonly isEnabled: boolean;
  readonly scope: ChannelScope;
  readonly monitorIds: readonly string[];
  readonly lastTest: ChannelTestDto | null;
  readonly createdAt: string;
  readonly updatedAt: string;
}

/** The only answer with a signing secret. Null for email. */
export interface ChannelSecretDto {
  readonly channel: ChannelDto;
  readonly signingSecret: string | null;
}

export interface ChannelInput {
  readonly type: ChannelType;
  readonly name: string;
  readonly target: string;
  readonly scope: ChannelScope;
  readonly monitorIds: readonly string[];
  readonly isEnabled?: boolean;
}

export interface MonitorChannelsDto {
  readonly channelIds: readonly string[];
}

export type ChartRange = '24h' | '7d' | '30d' | '90d';
export type ChartResolution = 'Raw' | 'Hour' | 'Day';

/** Without counted checks every figure is null: a gap, not a zero. */
export interface ChartPointDto {
  readonly start: string;
  readonly checks: number;
  readonly failures: number;
  readonly uptimePercent: number | null;
  readonly averageMs: number | null;
  readonly p50Ms: number | null;
  readonly p95Ms: number | null;
  readonly p99Ms: number | null;
}

export type ChartSummaryDto = Omit<ChartPointDto, 'start'>;

export interface IncidentMarkerDto {
  readonly id: string;
  readonly monitorId: string;
  readonly startedAt: string;
  readonly resolvedAt: string | null;
  readonly cause: string;
}

export interface MonitorChartDto {
  readonly from: string;
  readonly to: string;
  readonly resolution: ChartResolution;
  readonly stepSeconds: number;
  readonly summary: ChartSummaryDto;
  readonly points: readonly ChartPointDto[];
  readonly incidents: readonly IncidentMarkerDto[];
  readonly incidentsTruncated: boolean;
}

export interface OrganizationChartDto {
  readonly from: string;
  readonly to: string;
  readonly resolution: ChartResolution;
  readonly summary: ChartSummaryDto;
  readonly monitors: readonly { readonly id: string; readonly name: string; readonly checks: number; readonly uptimePercent: number | null }[];
  readonly incidents: number;
}

export type PublicState = 'operational' | 'degraded' | 'down' | 'unknown';

/** One day of a monitor on a public status page. Without checks the uptime is null: no data. */
export interface PublicDayDto {
  readonly date: string;
  readonly checks: number;
  readonly failures: number;
  readonly uptimePercent: number | null;
}

export interface PublicMonitorDto {
  readonly name: string;
  readonly state: PublicState;
  readonly uptimePercent: number | null;
  readonly days: readonly PublicDayDto[];
}

export interface PublicIncidentDto {
  readonly monitor: string;
  readonly startedAt: string;
  readonly resolvedAt: string | null;
  readonly durationSeconds: number;
  readonly ongoing: boolean;
}

/** What anybody may see of a published status page. */
export interface PublicStatusPageDto {
  readonly title: string;
  readonly description: string | null;
  readonly noIndex: boolean;
  readonly state: PublicState;
  readonly generatedAt: string;
  readonly monitors: readonly PublicMonitorDto[];
  readonly incidents: readonly PublicIncidentDto[];
}

/** A monitor shown on a status page, under its public name. */
export interface ShownMonitorDto {
  readonly monitorId: string;
  readonly displayName: string;
  readonly monitorName: string;
}

export interface StatusPageDto {
  readonly id: string;
  readonly slug: string;
  readonly title: string;
  readonly description: string | null;
  readonly noIndex: boolean;
  readonly isPublished: boolean;
  readonly publishedAt: string | null;
  readonly updatedAt: string;
  readonly monitors: readonly ShownMonitorDto[];
}

export interface StatusPageListItemDto {
  readonly id: string;
  readonly slug: string;
  readonly title: string;
  readonly isPublished: boolean;
  readonly monitors: number;
  readonly updatedAt: string;
}

export interface StatusPageInput {
  readonly slug: string;
  readonly title: string;
  readonly description: string | null;
  readonly noIndex: boolean;
  readonly monitors: readonly { readonly monitorId: string; readonly displayName: string }[];
}

/** docs/api.md. Scopes do not include each other. */
export const API_KEY_SCOPES = ['monitors:read', 'monitors:write', 'results:read', 'incidents:read'] as const;

export type ApiKeyScope = (typeof API_KEY_SCOPES)[number];

/** A key as it is listed: never the secret, which only CreatedApiKeyDto carries, once. */
export interface ApiKeyDto {
  readonly id: string;
  readonly name: string;
  readonly prefix: string;
  readonly scopes: readonly ApiKeyScope[];
  readonly createdAt: string;
  readonly expiresAt: string | null;
  readonly lastUsedAt: string | null;
  readonly revokedAt: string | null;
}

export interface CreatedApiKeyDto {
  readonly apiKey: ApiKeyDto;
  readonly key: string;
}

export interface CreateApiKeyInput {
  readonly name: string;
  readonly scopes: readonly ApiKeyScope[];
  readonly expiresAt: string | null;
}
