# ADR 0019: Rate limiting with GCRA on Redis, open to an in-process fallback

- Status: Accepted
- Date: 2026-12-06

## Context

Several API instances must share one limit per client. Sign-in and registration are the abuse surface for people (password
guessing, mail bombing through "resend" and "forgot password"); API keys are the surface for programs; the public status page is
the only endpoint anybody can call (ADR 0016 limited it in process). Limits must be exact enough to test at their boundaries,
cheap per request, and must not turn a Redis outage into an API outage.

## Decision

**Algorithm: a token bucket, implemented as GCRA.** A bucket of `capacity` requests per `period` refills continuously; a full
bucket allows a burst of all of them, then one request per `period / capacity`. The generic cell rate algorithm stores this as one
number per bucket, the theoretical arrival time. Times are integers in units of 1/capacity milliseconds counted from 2026-01-01,
so one request costs exactly `period` units: there is no rounding at the boundaries (a token is back after exactly 20 seconds at
3 per minute, not 19.999 or 20.001), and Lua's doubles stay exact below 2^53, which limits a bucket to 10,000 requests per period.
Because the unit depends on the capacity, a stored time is only meaningful for the capacity it was written with. *Added later:*
the state is kept per capacity (key suffix `:c<capacity>`), so when a plan change or a setting resizes a bucket, the bucket of the
new size starts full instead of reading the old time as one far in the future (docs/plans.md).

- *Fixed window*: allows twice the limit around a window boundary.
- *Sliding log*: exact, but one sorted-set entry per request.
- *Sliding window counter*: an approximation of the above.

GCRA is exact, O(1) in time and memory, and its burst is explicit.

**Atomic in Redis.** One Lua script per request checks every bucket of the request and takes from all of them or from none
(per key *and* per organization). Keys are `<prefix><policy>:<subject>` and expire when the bucket would be full again. The time
comes from the API's `TimeProvider` and is passed in. Tests can therefore set the time, and instances need synchronised clocks;
a clock that goes back adds nothing.

**Policies (one class each).**

| Policy | Subject | Default | Applies to |
|---|---|---|---|
| `auth` | client address | 20 per minute | register, confirm-email, resend-confirmation, login, refresh, forgot-password, reset-password, invitation preview and accept, and every request whose API key failed |
| `public-status` | client address | 120 per minute | `GET /public/status/{slug}` |
| `api-key` | key, and organization | 120 per minute per key; the plan's `api_requests_per_minute` for all keys of an organization (Free 60, Pro 600) | every request authenticated by a key |

Signed-in web traffic is not limited: the abuse surface for people is signing in, and the web client makes short bursts.

**Amended (phase 6, part B): per user.** Signed-in requests without a policy of their own now take from a bucket per user,
`RateLimiting:UserPerMinute` (600). Measured from the web client: a visible monitor page refreshes every 15 seconds with 7 requests
(monitor, chart, two result lists, two stat ranges, incidents), so 28 a minute per tab; hidden tabs do not poll; opening a page
takes about 10. 600 leaves room for about 20 visible monitor pages of one person at once, and stops a runaway or stolen session from
sending the heavy chart and statistics queries without end. The cost is one Redis call per request, which fails open like the others.
API keys and the sign-in endpoints keep their own buckets.

**Which client address.** By default the address of the TCP connection; `X-Forwarded-For` is ignored, so a client cannot pick
its own bucket by sending the header. Behind a reverse proxy every visitor would then share the proxy's bucket, so
`ReverseProxy:Enabled` switches on ASP.NET's forwarded headers with a precise trust list:

- `ReverseProxy:TrustedProxies` (addresses) and `ReverseProxy:TrustedNetworks` (CIDR); at least one entry, no `/0` network, every
  entry valid, otherwise the API does not start. The built-in default that trusts loopback is removed.
- `ReverseProxy:Hops` (1): the header is read from the right, one entry per trusted proxy. With one proxy the address is the last
  entry, the one the proxy appended; whatever the client wrote before it is never used. With two proxies (`Hops=2`) the inner
  proxy must be trusted and the edge proxy must be in a trusted network as well.
- Only `X-Forwarded-For` is read; scheme and host are not taken from headers (cookies are always `Secure`).
- The middleware runs first, so logs, sessions (`client address` of a refresh token) and every rate limit see the same address.

Tests: `ForwardedHeadersTests` (off by default, a trusted proxy, a client sending the header itself, entries written by the client
before the proxy's, two hops, and five settings that stop the start).

**Answers.** Every limited request gets `X-RateLimit-Limit` (capacity of the tightest bucket), `X-RateLimit-Remaining` and
`X-RateLimit-Reset` (seconds until that bucket is full). A refusal is `429` problem+json with the code `rate_limited` and
`Retry-After` in whole seconds, rounded up, so a client that waits that long is accepted. When several buckets refuse, the
answer waits for the slowest.

**When Redis is down: fail open to a bucket in process.** Each instance then decides with the same algorithm and limits in memory
(`InMemoryRateLimitStore`, which passes the same contract tests as the Redis store). The API stays available and limits stay
in place per instance, so with N instances a client can get up to N times the limit during the outage. While disconnected the
Redis store fails at once instead of waiting for a timeout. The fallback is counted (`pingra.rate_limit.store_fallbacks`) and
logged once per outage. Cancellations and programming errors are not treated as an outage.

Fail closed was rejected: a Redis outage would then stop sign-in and the public status page, the page people open exactly when
something is broken. The limits protect against abuse, they are not a security boundary: passwords are stored with a slow hash
and keys have 256 random bits. Failing open with no limit was rejected as well, because an outage would remove all protection
from sign-in.

**Metric.** `pingra.rate_limit.rejections` (tag `policy`) on the meter `Pingra.RateLimiting`, ready for the exporter of part C.

## Consequences

- The in-process limiter of ADR 0016 is gone; the public status limit is now a token bucket in Redis, still per address
  (`RateLimiting:PublicStatusPerMinute`, formerly `PublicStatus:RequestsPerMinute`).
- Settings: `RateLimiting:KeyPrefix`, `AuthPerMinute`, `PublicStatusPerMinute`, `ApiKeyPerMinute` (1 to 10,000).
- Tests: one contract for both stores at exact boundaries (refill, capacity, clock going back, buckets taken together or not at
  all, parallel requests in Redis); API tests per address, per key, per organization by plan, keys and addresses counted apart,
  failed keys counted against the address, and Redis unreachable. The clock is frozen and moved only by the tests.
