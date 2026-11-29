// Fails when the client uses something that is forbidden everywhere. Runs before the unit tests and the build.
import { readFileSync, readdirSync } from 'node:fs';
import { join, relative, sep } from 'node:path';
import { fileURLToPath } from 'node:url';

const RULES = [
  [/innerHTML|outerHTML|insertAdjacentHTML|document\.write|srcdoc/i, 'raw HTML', []],
  [/bypassSecurityTrust/, 'bypassing the sanitizer', []],
  [/\b(localStorage|sessionStorage)\b/, 'storage outside the injection tokens', ['core/platform/tokens.ts']],
  [/\bnew Date\(\)|Date\.now\(/, 'the system clock outside CLOCK', ['core/platform/tokens.ts']],
  [/\bsetTimeout\(|\bsetInterval\(/, 'timers outside CLOCK', ['core/platform/tokens.ts']],
  [/navigator\.locks|BroadcastChannel\(/, 'browser APIs outside the injection tokens', ['core/platform/tokens.ts']],
  [/https?:\/\//, 'an absolute URL (same origin only)', []],
  [/\beval\(|new Function\(/, 'dynamic code', []],
];

export function violations(file, text) {
  return RULES.filter(([pattern, , allowed]) => !allowed.includes(file) && pattern.test(text)).map(([, what]) => `${file}: ${what}`);
}

const root = fileURLToPath(new URL('../src/app', import.meta.url));
const files = readdirSync(root, { recursive: true })
  .map((f) => f.split(sep).join('/'))
  .filter((f) => /\.(ts|html)$/.test(f) && !f.endsWith('.spec.ts'));

// The check checks itself: a rule that no longer matches anything must not pass silently.
const samples = ['[innerHTML]="x"', 'bypassSecurityTrustHtml(x)', 'localStorage.x', 'new Date()', 'setTimeout(x)', 'navigator.locks', '"https://x"', 'eval(x)'];
const broken = samples.filter((sample) => violations('sample.ts', sample).length === 0);
const found = files.flatMap((f) => violations(f, readFileSync(join(root, f), 'utf8')));

if (broken.length > 0 || files.length < 30 || found.length > 0) {
  console.error([...broken.map((s) => `rule does not detect: ${s}`), `${files.length} files`, ...found].join('\n'));
  process.exit(1);
}
console.log(`source check: OK (${relative(process.cwd(), root)}, ${files.length} files)`);
