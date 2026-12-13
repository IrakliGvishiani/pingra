import { NotConverted, RunRequestInput } from '../../core/api/request-models';
import { Pair, RequestDraft, toRunInput } from './request-draft';
import { isSecretLike } from './secret-names';

/**
 * What POST /monitor will make of the draft, shown before anything is created. The server applies the rules again and returns its
 * own notConverted list, which the page shows after creating (docs/request-runner.md, "Turning a request into a monitor").
 */
export interface MonitorPreview {
  readonly supported: boolean;
  readonly unsupported: string | null;
  /** A suggestion: host and path. */
  readonly name: string;
  readonly converted: readonly string[];
  /** Values the history did not store, which are left out of the request. */
  readonly notConverted: readonly NotConverted[];
  /** The draft without what is left out. */
  readonly request: RunRequestInput;
}

const MONITOR_METHODS: readonly string[] = ['GET', 'HEAD', 'POST'];
const NOT_STORED = 'The value was not stored in the history. Enter it again, or add it to the monitor.';
const BODY_NOT_STORED = {
  redacted: 'The body had secret values that were not stored in the history.',
  omitted: 'The body was not stored in the history.',
} as const;

export function previewMonitor(draft: RequestDraft): MonitorPreview {
  const stillMissing = (p: Pair) => p.missing && p.value === '';
  const notConverted: NotConverted[] = [
    ...draft.query.filter(stillMissing).map((p) => ({ part: `query:${p.name}`, reason: NOT_STORED })),
    ...draft.headers.filter(stillMissing).map((p) => ({ part: `header:${p.name}`, reason: NOT_STORED })),
    ...(draft.bodyType === 'form' ? draft.form.filter(stillMissing).map((p) => ({ part: `form:${p.name}`, reason: NOT_STORED })) : []),
  ];
  const bodyLeftOut = draft.bodyType !== 'none' && draft.bodyNote !== null;
  if (bodyLeftOut) {
    notConverted.push({ part: 'body', reason: BODY_NOT_STORED[draft.bodyNote!] });
  }

  const kept: RequestDraft = {
    ...draft,
    query: draft.query.filter((p) => !stillMissing(p)),
    headers: draft.headers.filter((p) => !stillMissing(p)),
    form: draft.form.filter((p) => !stillMissing(p)),
    bodyType: bodyLeftOut ? 'none' : draft.bodyType,
  };
  const request = toRunInput(kept);
  const supported = MONITOR_METHODS.includes(draft.method);

  return {
    supported,
    unsupported: supported ? null : `Monitors use GET, HEAD or POST; a ${draft.method} request cannot become a monitor.`,
    name: suggestedName(request.url),
    converted: [
      `${request.method} ${request.url}`,
      ...(request.query.length > 0 ? [`Query: ${request.query.map((p) => p.name).join(', ')}`] : []),
      ...request.headers.map((h) => `Header ${h.name}${h.isSecret || isSecretLike(h.name) ? ' (secret, stored encrypted)' : ''}`),
      ...(request.auth.type !== 'none' ? ['Authorization from Auth (secret, stored encrypted)'] : []),
      ...(request.body.type !== 'none' ? [`Body (${request.body.type})`] : []),
    ],
    notConverted,
    request,
  };
}

function suggestedName(url: string): string {
  try {
    const parsed = new URL(url);
    return parsed.pathname === '/' ? parsed.host : `${parsed.host}${parsed.pathname}`;
  } catch {
    return url;
  }
}
