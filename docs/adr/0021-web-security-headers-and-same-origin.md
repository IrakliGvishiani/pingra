# ADR 0021: Security headers of the web client, one origin, no CORS

- Status: Accepted
- Date: 2026-12-06

## Context

The API already answered with strict headers (ADR 0016). The web client had none: it only ran on the Angular development server,
and the repository had no way to serve the built client. An injected script would have had nothing in its way, any site could
frame the application (clickjacking), and full URLs could leak through the referrer.

## Decision

**One origin.** `docker/web.Dockerfile` builds the client and serves it with nginx (unprivileged, port 8080). The same nginx passes
`/api/` to the API, so the browser talks to one origin. The API sends no CORS headers at all, on any endpoint and for any origin
(`CrossOriginTests`). Programs use API keys and need no CORS; a page elsewhere can neither read answers nor make use of the
refresh cookie, which is `SameSite=Strict`, `HttpOnly` and `Secure` anyway.

**Headers of the client** (`docker/nginx/security-headers.conf`, in every location because nginx drops inherited `add_header`):

| Header | Value | Why |
| --- | --- | --- |
| Content-Security-Policy | `default-src 'self'; script-src 'self'; style-src 'self' 'nonce-…'; img-src 'self' data:; font-src 'self'; connect-src 'self'; object-src 'none'; base-uri 'self'; form-action 'self'; frame-ancestors 'none'` | Only the application's own scripts; no inline script, no `eval`; styles that Angular adds carry the nonce |
| Referrer-Policy | `no-referrer` | Nothing of a URL leaves the application |
| X-Content-Type-Options | `nosniff` | |
| X-Frame-Options | `DENY` | `frame-ancestors` for older browsers. Status pages are not meant to be embedded |
| Cross-Origin-Opener-Policy | `same-origin` | No window handle for pages that the application opens |
| Permissions-Policy | camera, microphone, geolocation, payment, USB off | Not used |

**The nonce.** Angular adds `<style>` elements at run time. Instead of `'unsafe-inline'` they carry a nonce: `index.html` has
`ngCspNonce="PINGRA_CSP_NONCE"`, nginx replaces it with `$request_id` (128 random bits, new for every answer) and puts the same value
into the header. The document is `Cache-Control: no-store`, so a nonce is never reused; files with a content hash are cached for a
year. The production build does not inline critical CSS (`inlineCritical: false`): that feature loads the style sheet with an
inline `onload` handler, which `script-src 'self'` forbids.

**Checks.** `web/e2e/headers.mjs` checks the headers, a new nonce per answer, caching, 404 for missing files, and loads the
application in headless Chromium on the pages that need no API: any CSP violation fails it. CI runs it on every change against
nginx with the configuration of the image. The manual end-to-end job now runs the whole smoke flow against the built image, so
every signed-in page runs under the policy; it fails on console errors, and a violation is one.

**Behind the web image** the API sees nginx as its client. For rate limits per visitor, set `ReverseProxy__Enabled=true` and the
address or network of nginx (ADR 0019); Compose leaves it off, its rate limits then count all visitors of the web image together.

## Consequences

- An injected script cannot run, and the application cannot be framed.
- New inline scripts or event handlers in `index.html`, or a library that inserts styles without the nonce, fail the check.
- `upgrade-insecure-requests` and HSTS are not set: the image is plain HTTP for local use. A deployment with TLS adds them at its
  edge (docs/operations.md).
- Building the web image takes minutes, so Compose has it in a profile of its own (`--profile web`).
