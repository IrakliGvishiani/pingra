import { HttpErrorResponse } from '@angular/common/http';

export interface PlanUsage {
  readonly limit: number;
  readonly usage: number;
}

/** A failed API call. Code decides by `code` and `fields`, never by the text the server sent. */
export class ApiError extends Error {
  constructor(
    /** HTTP status, 0 when no answer arrived. */
    readonly status: number,
    /** Stable code of the API, or a client-side one: network_error, unexpected_response. */
    readonly code: string,
    /** Field name to field codes. */
    readonly fields: Readonly<Record<string, readonly string[]>> = {},
    readonly correlationId: string | null = null,
    /** Of a reached plan limit. */
    readonly usage: PlanUsage | null = null,
  ) {
    super(code);
    this.name = 'ApiError';
  }

  static from(error: unknown): ApiError {
    if (error instanceof ApiError) {
      return error;
    }

    if (!(error instanceof HttpErrorResponse) || error.status === 0) {
      return new ApiError(0, 'network_error');
    }

    const problem = asRecord(error.error);
    const code = problem['code'];
    const correlationId = problem['correlationId'];
    return new ApiError(
      error.status,
      typeof code === 'string' ? code : 'unexpected_response',
      fieldCodes(problem['errors']),
      typeof correlationId === 'string' ? correlationId : null,
      planUsage(problem),
    );
  }
}

function planUsage(problem: Record<string, unknown>): PlanUsage | null {
  const { limit, usage } = problem;
  return typeof limit === 'number' && typeof usage === 'number' ? { limit, usage } : null;
}

function fieldCodes(errors: unknown): Record<string, string[]> {
  const result: Record<string, string[]> = {};
  for (const [field, problems] of Object.entries(asRecord(errors))) {
    if (Array.isArray(problems)) {
      result[field] = problems.map((p) => asRecord(p)['code']).filter((c) => typeof c === 'string');
    }
  }
  return result;
}

function asRecord(value: unknown): Record<string, unknown> {
  return typeof value === 'object' && value !== null ? (value as Record<string, unknown>) : {};
}
