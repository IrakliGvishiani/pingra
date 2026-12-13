import { BodyType } from '../../core/api/request-models';
import { Pair, RequestDraft } from './request-draft';
import { isSecretLike } from './secret-names';

/** Stands for a secret value in a copied command. Quoted, so the shell does not read it as a redirection. */
export const SECRET_PLACEHOLDER = '<secret>';

/** The Content-Type the runner sends for a body type when no header sets one (docs/request-runner.md). */
export const BODY_CONTENT_TYPES: Readonly<Record<BodyType, string | null>> = {
  none: null,
  json: 'application/json',
  text: 'text/plain; charset=utf-8',
  form: 'application/x-www-form-urlencoded',
};

const filled = (pairs: readonly Pair[]) => pairs.filter((p) => p.name.trim() !== '' || p.value !== '');
const secretHeader = (p: Pair) => p.secret || isSecretLike(p.name);

/**
 * Where the draft has secret values, with the name heuristic of the server: auth, headers that are marked or have a secret name,
 * params, form fields and JSON properties with a secret name. A JSON body that cannot be read counts as one: it may hide a secret.
 * A secret in a text body or in the path is not found (the same limit as the history).
 */
export function secretParts(draft: RequestDraft): string[] {
  const parts = [
    ...filled(draft.query).filter((p) => p.value !== '' && isSecretLike(p.name)).map((p) => `param ${p.name}`),
    ...filled(draft.headers).filter((p) => p.value !== '' && secretHeader(p)).map((p) => `header ${p.name}`),
  ];
  if (draft.authType !== 'none') {
    parts.push(`Authorization (${draft.authType})`);
  }
  if (draft.bodyType === 'form') {
    parts.push(...filled(draft.form).filter((p) => p.value !== '' && isSecretLike(p.name)).map((p) => `form field ${p.name}`));
  } else if (draft.bodyType === 'json' && draft.content.trim() !== '') {
    const paths = secretPaths(draft.content);
    parts.push(...(paths === null ? ['body (not valid JSON)'] : paths.map((path) => `body ${path}`)));
  }
  return parts;
}

/** A POSIX shell command (bash, zsh, Git Bash) that sends the same request. Secret values only with includeSecrets. */
export function toCurl(draft: RequestDraft, includeSecrets: boolean): string {
  const hide = (secret: boolean, value: string) => (secret && !includeSecrets ? SECRET_PLACEHOLDER : value);
  const encodePair = (p: Pair) => `${encodeURIComponent(p.name)}=${hide(isSecretLike(p.name), encodeURIComponent(p.value))}`;

  const query = filled(draft.query).map(encodePair).join('&');
  const url = draft.url.trim();
  const target = query === '' ? url : `${url}${url.includes('?') ? '&' : '?'}${query}`;
  const method = draft.method === 'GET' ? '' : draft.method === 'HEAD' ? ' --head' : ` -X ${draft.method}`;
  const lines = [`curl${method} ${quote(target)}`];

  const headers = filled(draft.headers);
  lines.push(...headers.map((p) => `-H ${quote(`${p.name}: ${hide(secretHeader(p), p.value)}`)}`));
  if (draft.authType === 'bearer') {
    lines.push(`-H ${quote(`Authorization: Bearer ${hide(true, draft.token)}`)}`);
  } else if (draft.authType === 'basic') {
    lines.push(`-u ${quote(`${draft.username}:${hide(true, draft.password)}`)}`);
  }

  const contentType = BODY_CONTENT_TYPES[draft.bodyType];
  if (contentType !== null) {
    if (!headers.some((p) => p.name.trim().toLowerCase() === 'content-type')) {
      lines.push(`-H ${quote(`Content-Type: ${contentType}`)}`);
    }
    lines.push(`--data-raw ${quote(bodyOf(draft, includeSecrets, encodePair))}`);
  }
  return lines.join(' \\\n  ');
}

function bodyOf(draft: RequestDraft, includeSecrets: boolean, encodePair: (p: Pair) => string): string {
  if (draft.bodyType === 'form') {
    return filled(draft.form).map(encodePair).join('&');
  }
  if (draft.bodyType !== 'json' || includeSecrets) {
    return draft.content;
  }
  const paths = secretPaths(draft.content);
  if (paths === null) {
    return draft.content.trim() === '' ? draft.content : SECRET_PLACEHOLDER;
  }
  return paths.length === 0 ? draft.content : JSON.stringify(redact(JSON.parse(draft.content)));
}

/** Single quotes keep everything literal in a POSIX shell; a single quote itself is closed, escaped and reopened. */
function quote(text: string): string {
  return `'${text.replace(/'/g, `'\\''`)}'`;
}

/** Paths of the properties with a secret name (a.b, list[0].c), or null when the text is not JSON. */
function secretPaths(json: string): string[] | null {
  let root: unknown;
  try {
    root = JSON.parse(json);
  } catch {
    return null;
  }
  const paths: string[] = [];
  const walk = (node: unknown, path: string) => {
    if (Array.isArray(node)) {
      node.forEach((child, i) => walk(child, `${path}[${i}]`));
    } else if (node !== null && typeof node === 'object') {
      for (const [name, child] of Object.entries(node)) {
        const here = path === '' ? name : `${path}.${name}`;
        if (isSecretLike(name)) {
          paths.push(here);
        } else {
          walk(child, here);
        }
      }
    }
  };
  walk(root, '');
  return paths;
}

function redact(node: unknown): unknown {
  if (Array.isArray(node)) {
    return node.map(redact);
  }
  if (node !== null && typeof node === 'object') {
    return Object.fromEntries(Object.entries(node).map(([name, child]) => [name, isSecretLike(name) ? SECRET_PLACEHOLDER : redact(child)]));
  }
  return node;
}
