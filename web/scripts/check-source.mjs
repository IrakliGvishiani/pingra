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

// A navigation that nobody waits for can end after its test, and its rejection is then blamed on another one. In the
// client it is allowed with "void" and the reason in a comment above. Only direct calls are found.
export function floatingNavigations(file, text) {
  const lines = text.split('\n');
  return lines.flatMap((line, i) => {
    const call = /^\s*(void\s+)?[\w.$!]+(?:\([\w.$]*\))?[\w.$!]*\.(?:navigate|navigateByUrl)\(/.exec(line);
    if (!call || /^\s*(?:await|return|const|let|=>)\b/.test(line)) return [];
    const explained = call[1] && !file.endsWith('.spec.ts') && /^\s*(?:\/\/|\*)/.test(lines[i - 1] ?? '');
    return explained ? [] : [`${file}:${i + 1}: a navigation that nobody waits for`];
  });
}

const specs = readdirSync(root, { recursive: true })
  .map((f) => f.split(sep).join('/'))
  .filter((f) => f.endsWith('.spec.ts'));
const FLOATING = [
  ['a.spec.ts', "      TestBed.inject(Router).navigateByUrl('/x');"],
  ['a.spec.ts', '  harness.navigateByUrl(path);'],
  ['a.spec.ts', "  // why\n  void router.navigate(['/x']);"],
  ['a.ts', "    this.router.navigate(['/x']);"],
  ['a.ts', "    void this.router.navigate(['/x']);"],
];
const FINE = [
  ['a.spec.ts', '  await harness.navigateByUrl(path);'],
  ['a.ts', "    // why\n    void this.router.navigate(['/x']);"],
  ['a.ts', '    return this.router.navigate([x]);'],
  ['a.ts', '  private navigate(queryParams: Record<string, unknown>): Promise<boolean> {'],
];

// The check checks itself: a rule that no longer matches anything must not pass silently.
const samples = ['[innerHTML]="x"', 'bypassSecurityTrustHtml(x)', 'localStorage.x', 'new Date()', 'setTimeout(x)', 'navigator.locks', '"https://x"', 'eval(x)'];
const broken = samples.filter((sample) => violations('sample.ts', sample).length === 0);
broken.push(...FLOATING.filter(([f, t]) => floatingNavigations(f, t).length === 0).map(([, t]) => t));
broken.push(...FINE.filter(([f, t]) => floatingNavigations(f, t).length > 0).map(([, t]) => t));
const read = (f) => readFileSync(join(root, f), 'utf8');
const found = [
  ...files.flatMap((f) => violations(f, read(f))),
  ...[...files, ...specs].flatMap((f) => floatingNavigations(f, read(f))),
];

if (broken.length > 0 || files.length < 30 || specs.length < 10 || found.length > 0) {
  console.error([...broken.map((s) => `rule is wrong about: ${s}`), `${files.length} files`, ...found].join('\n'));
  process.exit(1);
}
console.log(`source check: OK (${relative(process.cwd(), root)}, ${files.length} files, ${specs.length} specs)`);
