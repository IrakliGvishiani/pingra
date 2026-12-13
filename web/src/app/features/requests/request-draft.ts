import { AuthType, BodyType, NameValueInput, RequestMethod, RequestRun, RunRequestInput } from '../../core/api/request-models';
import { REDACTED, isSecretLike } from './secret-names';

/** One row of params, headers or form fields. */
export interface Pair {
  readonly id: number;
  readonly name: string;
  readonly value: string;
  /** Marked as secret by the user (headers only), or a header whose value the history did not keep. */
  readonly secret: boolean;
  /** Loaded from the history without its value, which was never stored. */
  readonly missing: boolean;
}

/** What the editor holds. Immutable: every change makes a new draft. */
export interface RequestDraft {
  readonly method: RequestMethod;
  readonly url: string;
  readonly query: readonly Pair[];
  readonly headers: readonly Pair[];
  readonly bodyType: BodyType;
  readonly content: string;
  readonly form: readonly Pair[];
  /** A body of the history whose secret values became ***, or that was not stored at all. Cleared when the body is edited. */
  readonly bodyNote: 'redacted' | 'omitted' | null;
  readonly authType: AuthType;
  readonly token: string;
  readonly username: string;
  readonly password: string;
}

let nextId = 0;

export function newPair(name = '', value = '', secret = false, missing = false): Pair {
  return { id: ++nextId, name, value, secret, missing };
}

export function emptyDraft(): RequestDraft {
  return {
    method: 'GET',
    url: '',
    query: [],
    headers: [],
    bodyType: 'none',
    content: '',
    form: [],
    bodyNote: null,
    authType: 'none',
    token: '',
    username: '',
    password: '',
  };
}

const filled = (pairs: readonly Pair[]) => pairs.filter((p) => p.name.trim() !== '' || p.value !== '');
const plain = (p: Pair): NameValueInput => ({ name: p.name, value: p.value });

/** The input of POST /run. Rows without name and value are left out; what is not chosen is not sent. */
export function toRunInput(draft: RequestDraft): RunRequestInput {
  return {
    method: draft.method,
    url: draft.url.trim(),
    query: filled(draft.query).map(plain),
    headers: filled(draft.headers).map((p) => (p.secret ? { ...plain(p), isSecret: true } : plain(p))),
    body: body(draft),
    auth: auth(draft),
  };
}

function body(draft: RequestDraft): RunRequestInput['body'] {
  switch (draft.bodyType) {
    case 'json':
    case 'text':
      return { type: draft.bodyType, content: draft.content };
    case 'form':
      return { type: 'form', form: filled(draft.form).map(plain) };
    default:
      return { type: 'none' };
  }
}

function auth(draft: RequestDraft): RunRequestInput['auth'] {
  switch (draft.authType) {
    case 'bearer':
      return { type: 'bearer', token: draft.token };
    case 'basic':
      return { type: 'basic', username: draft.username, password: draft.password };
    default:
      return { type: 'none' };
  }
}

/** A run of the history, back in the editor. Values that were never stored are empty and marked as missing. */
export function fromRun(run: RequestRun): RequestDraft {
  const start = run.url.indexOf('?');
  const form = run.bodyType === 'form' && run.body !== null ? pairsOf(run.body) : [];
  const redacted = (run.bodyType === 'json' || run.bodyType === 'text') && (run.body ?? '').includes(REDACTED);
  return {
    ...emptyDraft(),
    method: run.method,
    url: start < 0 ? run.url : run.url.slice(0, start),
    query: start < 0 ? [] : pairsOf(run.url.slice(start + 1)),
    headers: run.headers.map((h) => (h.valueStored ? newPair(h.name, h.value ?? '') : newPair(h.name, '', true, true))),
    bodyType: run.bodyType,
    content: run.bodyType === 'form' ? '' : (run.body ?? ''),
    form,
    bodyNote: run.bodyOmitted ? 'omitted' : redacted ? 'redacted' : null,
  };
}

/** a=1&b=%20 as pairs; a value of a secret-like name that the server replaced by *** is missing. */
function pairsOf(encoded: string): Pair[] {
  return encoded
    .split('&')
    .filter((pair) => pair !== '')
    .map((pair) => {
      const equals = pair.indexOf('=');
      const name = decode(equals < 0 ? pair : pair.slice(0, equals));
      const value = equals < 0 ? '' : decode(pair.slice(equals + 1));
      return value === REDACTED && isSecretLike(name) ? newPair(name, '', false, true) : newPair(name, value);
    });
}

function decode(text: string): string {
  try {
    return decodeURIComponent(text.replace(/\+/g, ' '));
  } catch {
    return text;
  }
}

/** Values of the history that still have to be typed again, by where they are. */
export function missingValues(draft: RequestDraft): string[] {
  const empty = (pairs: readonly Pair[]) => pairs.filter((p) => p.missing && p.value === '').map((p) => p.name);
  return [
    ...empty(draft.query).map((name) => `param ${name}`),
    ...empty(draft.headers).map((name) => `header ${name}`),
    ...(draft.bodyType === 'form' ? empty(draft.form).map((name) => `form field ${name}`) : []),
    ...(draft.bodyNote !== null && draft.bodyType !== 'none' ? ['body'] : []),
  ];
}
