// Security headers of the served web client (docker/nginx/web.conf.template, ADR 0021), and a check in headless Chromium that
// the application starts under its Content Security Policy without a single violation.
//   WEB_URL (http://127.0.0.1:8088): the web image, or nginx with the same configuration.
// Needs no API: the pages that are loaded work without one.
import { chromium } from 'playwright';

const WEB = process.env.WEB_URL ?? 'http://127.0.0.1:8088';
let failed = 0;

const check = (condition, message) => {
  if (condition) {
    console.log(`ok  ${message}`);
  } else {
    failed++;
    console.log(`FAILED: ${message}`);
  }
};

const directives = (csp) =>
  Object.fromEntries((csp ?? '').split(';').map((d) => d.trim().split(/\s+/)).filter((d) => d[0]).map(([name, ...values]) => [name, values]));

async function page(path) {
  const response = await fetch(`${WEB}${path}`, { redirect: 'manual' });
  return { response, headers: response.headers, body: await response.text() };
}

// The document: strict policy, a fresh nonce for every answer, the same nonce in the page for Angular's styles.
const first = await page('/');
const second = await page('/');
const csp = directives(first.headers.get('content-security-policy'));
const nonce = (csp['style-src'] ?? []).map((v) => /^'nonce-([A-Za-z0-9+/=_-]{16,})'$/.exec(v)?.[1]).find(Boolean);
check(first.response.status === 200, 'the start page is served');
check(JSON.stringify(csp['default-src']) === `["'self'"]`, "default-src 'self'");
check(JSON.stringify(csp['script-src']) === `["'self'"]`, "script-src 'self' only: no inline script, no eval");
check(nonce !== undefined && !(csp['style-src'] ?? []).includes("'unsafe-inline'"), 'inline styles only with a nonce');
check(first.body.toLowerCase().includes(`ngcspnonce="${nonce}"`.toLowerCase()), 'the page gives Angular the same nonce');
check(directives(second.headers.get('content-security-policy'))['style-src']?.join() !== csp['style-src']?.join(), 'each answer has a new nonce');
check(JSON.stringify(csp['frame-ancestors']) === `["'none'"]`, "frame-ancestors 'none'");
check(JSON.stringify(csp['object-src']) === `["'none'"]` && JSON.stringify(csp['base-uri']) === `["'self'"]`, "object-src 'none', base-uri 'self'");
check(JSON.stringify(csp['form-action']) === `["'self'"]` && JSON.stringify(csp['connect-src']) === `["'self'"]`, "form-action and connect-src 'self'");
check(first.headers.get('referrer-policy') === 'no-referrer', 'Referrer-Policy: no-referrer');
check(first.headers.get('x-content-type-options') === 'nosniff', 'X-Content-Type-Options: nosniff');
check(first.headers.get('x-frame-options') === 'DENY', 'X-Frame-Options: DENY (older browsers)');
check(first.headers.get('cross-origin-opener-policy') === 'same-origin', 'Cross-Origin-Opener-Policy: same-origin');
check((first.headers.get('permissions-policy') ?? '').includes('camera=()'), 'Permissions-Policy switches off what is not used');
check(first.headers.get('cache-control') === 'no-store', 'the document is never cached (its nonce must be new)');
check(!first.headers.has('access-control-allow-origin'), 'no CORS');
check(!/nginx\/\d/.test(first.headers.get('server') ?? ''), 'the server does not tell its version');

// A deep link is the application as well, with the same headers.
const deep = await page('/o/acme/monitors');
check(deep.response.status === 200 && deep.body.includes('<app-root'), 'a deep link is answered by the application');
check(deep.headers.get('content-security-policy')?.includes("frame-ancestors 'none'"), 'a deep link has the policy');

// Hashed files: cached for long, still not sniffed.
const script = /src="(main-[A-Z0-9]+\.js)"/i.exec(first.body)?.[1];
check(script !== undefined, 'the page loads a hashed main script');
if (script) {
  const asset = await page(`/${script}`);
  check(asset.response.status === 200 && /javascript/.test(asset.headers.get('content-type') ?? ''), 'the script is served as JavaScript');
  check((asset.headers.get('cache-control') ?? '').includes('immutable'), 'hashed files are cached as immutable');
  check(asset.headers.get('x-content-type-options') === 'nosniff', 'hashed files are not sniffed');
}

const missing = await page('/does-not-exist.js');
check(missing.response.status === 404, 'a missing file is 404, not the application');

// The application starts under the policy, on the pages that need no API.
const browser = await chromium.launch();
try {
  const context = await browser.newContext();
  await context.addInitScript(() => {
    window.__violations = [];
    document.addEventListener('securitypolicyviolation', (e) =>
      window.__violations.push(`${e.violatedDirective} ${e.blockedURI || 'inline'} ${e.sourceFile ?? ''}:${e.lineNumber ?? ''}`));
  });
  const tab = await context.newPage();
  const consoleErrors = [];
  tab.on('console', (m) => m.type() === 'error' && /Content.Security.Policy|CSP/i.test(m.text()) && consoleErrors.push(m.text()));
  for (const path of ['/', '/auth/login', '/auth/register', '/auth/forgot-password', '/about', '/status/no-such-page']) {
    await tab.goto(`${WEB}${path}`, { waitUntil: 'networkidle' });
    const started = await tab.evaluate(() => (document.querySelector('app-root')?.children.length ?? 0) > 0);
    const styled = await tab.evaluate(() => document.querySelectorAll('style[nonce]').length);
    const violations = await tab.evaluate(() => window.__violations);
    check(started, `${path}: the application started`);
    check(styled > 0, `${path}: Angular's styles carry the nonce`);
    check(violations.length === 0, `${path}: no CSP violation${violations.length ? `: ${violations.join(' | ')}` : ''}`);
  }
  check(consoleErrors.length === 0, `no CSP error in the console${consoleErrors.length ? `: ${consoleErrors.join(' | ')}` : ''}`);
} finally {
  await browser.close();
}

console.log(failed === 0 ? 'headers: OK' : `headers: ${failed} failed`);
process.exit(failed === 0 ? 0 : 1);
