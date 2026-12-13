import { MonitorDto } from './models';

/** The request runner (docs/request-runner.md). Every value from the target is text, shown as text. */

export const REQUEST_METHODS = ['GET', 'POST', 'PUT', 'PATCH', 'DELETE', 'HEAD', 'OPTIONS'] as const;
export type RequestMethod = (typeof REQUEST_METHODS)[number];

export type BodyType = 'none' | 'json' | 'text' | 'form';
export type AuthType = 'none' | 'bearer' | 'basic';

export interface NameValueInput {
  readonly name: string;
  readonly value: string;
  readonly isSecret?: boolean;
}

export interface RunRequestInput {
  readonly method: RequestMethod;
  readonly url: string;
  readonly query: readonly NameValueInput[];
  readonly headers: readonly NameValueInput[];
  readonly body: { readonly type: BodyType; readonly content?: string; readonly form?: readonly NameValueInput[] };
  readonly auth: { readonly type: AuthType; readonly token?: string; readonly username?: string; readonly password?: string };
}

export interface RunHop {
  readonly statusCode: number;
  readonly location: string;
}

export interface ResponseHeader {
  readonly name: string;
  readonly value: string;
}

export interface RunResult {
  readonly statusCode: number | null;
  readonly reason: string | null;
  readonly timings: { readonly totalMs: number; readonly headersMs: number | null; readonly bodyMs: number | null };
  readonly size: number | null;
  readonly truncated: boolean;
  readonly redirects: readonly RunHop[];
  readonly headers: readonly ResponseHeader[];
  readonly headersTruncated: boolean;
  readonly contentType: string | null;
  readonly body: string | null;
  /** binary or empty. */
  readonly bodyNotShown: string | null;
  readonly error: { readonly code: string; readonly message: string } | null;
}

export interface RunResponse {
  readonly historyId: string;
  readonly result: RunResult;
}

export interface RequestRunListItem {
  readonly id: string;
  readonly method: RequestMethod;
  readonly url: string;
  readonly statusCode: number | null;
  readonly errorCode: string | null;
  readonly durationMs: number;
  readonly ranAt: string;
  readonly userId: string;
}

/** A header of the history; the value of a secret was never stored. */
export interface StoredHeader {
  readonly name: string;
  readonly value: string | null;
  readonly valueStored: boolean;
}

export interface RequestRun extends RequestRunListItem {
  readonly headers: readonly StoredHeader[];
  readonly bodyType: BodyType;
  readonly body: string | null;
  readonly bodyOmitted: boolean;
}

export interface NotConverted {
  /** query:name, header:name or body. */
  readonly part: string;
  readonly reason: string;
}

export interface CreateMonitorFromRequestInput {
  readonly request: RunRequestInput;
  readonly name: string;
  readonly intervalSeconds: number;
}

export interface MonitorFromRequest {
  readonly monitor: MonitorDto;
  readonly notConverted: readonly NotConverted[];
}
