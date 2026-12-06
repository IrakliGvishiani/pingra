# ADR 0016: Caching and abuse protection of public status pages

- Status: Accepted, cache and rate limit amended in phase 6 (2026-12-06, see the end and ADR 0019)
- Date: 2026-12-04

## Context

`GET /api/v1/public/status/{slug}` is the only endpoint that anybody can call without an account, and the one most likely to be
called often: a status page is opened by many people at once exactly when something is down. Each read touches several tables (page,
monitors, open incidents, 90 daily rollups, incident history). The answer may be up to a minute old, but a page that was unpublished
must disappear at once, and a change of its settings should show at once.

## Decision

**Server cache keyed by version.** The read model is kept in an in-process `IMemoryCache` for `PublicStatus:CacheSeconds` (30) under
`public-status:{pageId}:{version}`. Every change of a page (settings, monitors, publish, unpublish) increments its version (optimistic
concurrency token), so the next read is a miss. An unpublished or deleted page is not found by the slug lookup, which is never cached,
so it disappears with the next request. Incidents that open or close are not part of the version: they show after at most 30 seconds.

**HTTP caching.** `Cache-Control: public, max-age=30` and a weak-compared `ETag` (a hash of the body). `If-None-Match` with a matching
tag gives `304` without a body. A visitor therefore sees an incident at most 60 seconds late (server and browser). The 404 is
`no-store` and has no tag, so a page that is published later shows at once.

**Rate limit per client address.** A fixed window of `PublicStatus:RequestsPerMinute` (120) requests per minute and address, then `429`
with `Retry-After` and the code `rate_limited`. Only this endpoint is limited in phase 5.

**Response hardening for every `/api` response.** `X-Content-Type-Options: nosniff`, `Referrer-Policy: no-referrer`,
`Content-Security-Policy: default-src 'none'; frame-ancestors 'none'` (a JSON answer loads nothing and is never framed), and
`Cache-Control: no-store` unless an endpoint sets its own. The public endpoint sets no cookie and has no CORS: the web client calls it
on the same origin, and other origins are not allowed to read it from a browser. A page can ask search engines not to index it: the
API sends `X-Robots-Tag: noindex`, and the web page adds `<meta name="robots" content="noindex">`.

## Alternatives

- **Redis as the cache** (docs/spec.md, section 4). Shared by all API instances, but one more network hop and serialisation for a
  30-second cache. With one API instance in phase 5 the memory cache is simpler. It moves to Redis with the distributed rate limits
  of phase 6.
- **Invalidation by events** (remove the entry when an incident opens or closes). Exact, but the Worker, which opens incidents, has
  no access to the API's memory. A short lifetime is enough for a public page.
- **A sliding window or a token bucket.** Smoother, but a fixed window is easy to explain and test, and the limit is generous.

## Consequences

- With several API instances each has its own cache and its own rate limit: a client can make N times the limit. Phase 6 moves both
  to Redis.
- The limit is per address as the API sees it. Behind a reverse proxy, the proxy has to be configured as trusted
  (`ForwardedHeaders` with known proxies), or all visitors share one window. That configuration is not part of phase 5.
- The ETag changes when the cached read model is rebuilt, because the body contains `generatedAt`. Within the 30 seconds a
  revalidation costs no database read and sends no body.
- Tests: `PublicStatusSecurityTests` (cache, ETag, 304, no-store 404, headers, no cookies, no CORS) and `PublicStatusRateLimitTests`
  (429, Retry-After, one window per address, other endpoints not limited). Mutation checks: a cache key without the version and one
  window for everybody are both caught.

## Amendment (phase 6, 2026-12-06): Redis cache, invalidation by the Worker, rate limit in Redis

The two alternatives above that were postponed are now taken, because API keys and several API instances made them necessary.

**Cache in Redis.** `RedisPublicStatusCache` keeps the read model as JSON under
`<Redis:KeyPrefix>status:page:{pageId}:{pageVersion}:{organizationVersion}`, shared by all API instances. The page version works
as before. The **organization version** (`status:org:{organizationId}`, an integer) is incremented:

- by the Worker after the transaction that opened or closed an incident has been committed (`CompleteCheck`), and
- by the API after a monitor was paused (a pause closes the incident and turns the monitor unknown).

The next read after the signal is a miss, so a visitor sees an incident as soon as the signal is sent, plus at most the browser
cache (`max-age=30`). The Worker never touches API memory; it only writes one integer to Redis. Signalling after the commit
matters: a read between the commit and the signal caches the new state under the old version, which nobody asks for any more;
signalling before the commit could cache the old state under the new version.

**Safety net.** Each entry carries its end (`PublicStatus:CacheSeconds`, 30), checked against the `TimeProvider`, and Redis drops
it at the same time. A lost signal (Redis down while the Worker signals) is therefore visible for at most 30 seconds, as before.
Resume, deletion and other monitor changes are not signalled; they also show after at most 30 seconds.

**Without Redis.** The cache is skipped (every visit reads the database) and signals are dropped, with one warning per outage and
the counter `pingra.status_pages.signal_failures` (meter `Pingra.StatusPages`, tag `reason`: `unreachable` or `error`). Redis is a
cache here and never stops the page. The bump runs after the commit and never throws for Redis errors, so incidents open, close and
are committed exactly as without Redis; `StatusPageSignalFailureTests` prove it for an unreachable Redis and for an error answer.

**Rate limit.** Moved to the shared token bucket in Redis (ADR 0019): still per client address (behind a reverse proxy: the address
that a trusted proxy reports, `ReverseProxy:*`, see ADR 0019), `RateLimiting:PublicStatusPerMinute`
(120); `PublicStatus:RequestsPerMinute` is gone. The in-process `IMemoryCache` and `AddRateLimiter` are removed.

**Tests:** `PublicStatusCacheTests` (signal shows at once and not before, a signal of another organization changes nothing, the
lifetime with a frozen clock, a pause, two API instances share the cache, Redis unreachable) and `StatusPageSignalTests` in the
Worker (signals exactly when an incident opened or closed, and the change is visible in the database when the signal arrives).
