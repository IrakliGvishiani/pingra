# Pingra

Pingra monitors HTTP endpoints.
- Teams register their endpoints, and background workers check them on a schedule.
- Pingra records response times and uptime and opens an incident when an endpoint fails.
- It alerts by email or signed webhook, and can publish a public status page.

Pingra is a portfolio project. Its point is the backend under the product: scheduling with database leases across any number
of workers, a transactional outbox, multi-tenancy with row level security, time-series rollups, outbound requests that cannot
be turned against the internal network, API keys and rate limiting. The Angular client exists so the whole thing can be used
and demonstrated.

It runs locally with Docker Compose and is not hosted anywhere. The specification is in [docs/spec.md](docs/spec.md).

## What it does

- **Accounts and organizations:**
  - registration with email confirmation;
  - sign-in with a 15-minute access token and a rotating refresh token in an HttpOnly cookie;
  - password reset, and a lockout after 5 failed attempts;
  - organizations with the roles Owner, Admin, Member and Viewer, and invitations by email;
  - two plans, Free (5 monitors, 300 s interval, 7 days of raw results, 1 channel, 1 key, 1 status page, 60 requests per
    minute) and Pro (50, 30 s, 30 days, 10, 10, 5, 600), assigned by a platform admin in the API or on `/admin`; a downgrade
    deletes nothing ([docs/plans.md](docs/plans.md)).
- **Monitors:**
  - `GET`, `HEAD` or `POST`, with headers;
  - secret headers, encrypted at rest and never returned;
  - expected status codes (`200-299, 301`), an optional body text and an optional response-time limit;
  - how many failures make the monitor down, and how many successes make it up again;
  - an interval from 30 s (Pro) or 300 s (Free).
- **Checks:** run by background workers. Any number of workers can run and none checks a monitor twice at once. Outbound
  requests go only to public addresses.
- **Incidents and alerts:**
  - a state machine opens an incident after the configured failures and resolves it after the configured successes;
  - alerts go by email or by HMAC-signed webhook, at least once, retried for up to about 7 hours;
  - a monitor whose stored secret cannot be decrypted gets one message, and an all-clear when it works again.
- **Analytics:**
  - response-time charts with failures marked, and a table of recent checks;
  - uptime and p50/p95/p99 for 1 hour to 90 days, from raw results or hourly and daily rollups;
  - old data is deleted according to the plan.
- **Request runner:** a small, deliberately bounded Postman (ADR 0023). Members send one request from the server through the same
  SSRF guard as the checks and see status, time, size, headers, redirects and the body as text. The history of the organization
  keeps no secret values. A request can be copied as curl (secrets only when the user includes them) or turned into a monitor,
  with a list of what is and is not converted ([docs/request-runner.md](docs/request-runner.md)).
- **Public status pages:** 90 daily bars per monitor and ongoing incidents. No sign-in needed; cached by the server and the
  browser.
- **API keys:**
  - scoped keys for programs (`monitors:read`, `monitors:write`, `results:read`, `incidents:read`);
  - rate limits per key and per organization, with `429` and `Retry-After`;
  - an OpenAPI contract pinned by a test.
- **Operations:**
  - health endpoints, a Worker heartbeat, OpenTelemetry metrics for Prometheus, optional traces over OTLP, JSON logs;
  - a Compose profile with Prometheus and a Grafana dashboard.

## Architecture

```
browser ── web client (Angular, nginx, strict CSP) ──/api/──┐
programs (API key) ─────────────────────────────────────────┴── API (.NET 10) ──┬── PostgreSQL 19 (row level security)
                                                                                 ├── Redis 8 (status page cache, rate limits)
targets, webhook receivers, SMTP ◄── Worker (.NET 10, any number of instances) ──┘
```

The API and the Worker are two hosts of one modular monolith (Domain, Application, Infrastructure;
[ADR 0005](docs/adr/0005-modular-monolith.md)). They share the database and talk to each other only through it, plus one signal
through Redis. C4 diagrams (context, containers, components of the Worker): [docs/architecture](docs/architecture/README.md). The database
schema, one diagram per area: [data model](docs/architecture/data-model.md).

Key decisions, each with an ADR ([index](docs/adr/README.md)):

| Problem | Decision |
| --- | --- |
| Many workers, no double checks, no scheduler process | Due monitors are claimed with `FOR UPDATE SKIP LOCKED` and a lease that ends after the check's timeout plus a margin. A crashed worker's monitors come free when the lease ends. A late result of a lost lease is discarded. The time is a parameter, so tests control it ([0003](docs/adr/0003-scheduling-with-database-leases.md)) |
| An alert must not be lost or sent for a rolled-back incident | Transactional outbox: result, state change, incident and one row per alert in one transaction. A dispatcher claims rows with a lease and sends at least once, with a stable delivery id ([0004](docs/adr/0004-outbox-for-alerts.md), [0013](docs/adr/0013-outbox-delivery-and-webhook-signing.md)) |
| Customers choose the URLs the server requests (SSRF) | The connector resolves the name itself and classifies every address when it connects. It refuses private, loopback, link-local and similar ranges and blocked ports, and never follows redirects. Remaining risks: [docs/ssrf.md](docs/ssrf.md) ([0012](docs/adr/0012-check-execution.md)) |
| Secret headers and webhook secrets in the database | AES-256-GCM with a key id in every value. A new key can be made active while values under the old one stay readable; there is no job yet that re-encrypts old values ([0010](docs/adr/0010-secret-encryption.md)) |
| Percentiles over 90 days without scanning raw rows | Hourly and daily rollups with a fixed latency histogram, which can be merged across buckets and monitors. A watermark makes them idempotent and safe with several workers ([0014](docs/adr/0014-rollups-with-a-fixed-latency-histogram.md)) |
| One query filter forgotten = data of another tenant | EF Core query filters, and below them PostgreSQL row level security. The application logs in as a role that owns nothing. The few cross-tenant reads are named, and a test pins the list ([0006](docs/adr/0006-multi-tenancy.md), [0020](docs/adr/0020-row-level-security.md)) |
| Public status pages under load, without exposing tenant data | A read model of only what is public, cached in Redis and by the browser with ETags. The Worker bumps a version when an incident changes. One narrow, tested bypass of the tenant filter finds a page by its slug ([0016](docs/adr/0016-caching-and-abuse-protection-of-public-status-pages.md), [0017](docs/adr/0017-public-status-read-model-and-narrow-tenant-bypass.md)) |
| Abuse of sign-in, status pages and the API | GCRA token buckets in Redis per address, key, organization and user. If Redis is down, an in-process bucket with the same limits ([0019](docs/adr/0019-rate-limiting-with-gcra-on-redis.md)) |
| Script injection and clickjacking in the browser | nginx serves the client with `script-src 'self'`, a per-request nonce for styles and `frame-ancestors 'none'`. One origin, so no CORS ([0021](docs/adr/0021-web-security-headers-and-same-origin.md)) |
| Health and metrics without exposing internals | Public health says only the status. Details and `/metrics` are on a management port that is never published ([0022](docs/adr/0022-observability-and-the-management-port.md), [docs/observability.md](docs/observability.md)) |

## Tech stack

| Area | Technology |
| --- | --- |
| Backend | .NET 10, ASP.NET Core minimal APIs, EF Core 10 with Npgsql, Serilog, OpenTelemetry |
| Data | PostgreSQL 19, Redis 8 |
| Web | Angular 22 (standalone components, signals, zoneless), Angular Material 3, Vitest in headless Chromium, nginx |
| Tests | xUnit v3 on Microsoft.Testing.Platform, Testcontainers (real PostgreSQL and Redis), WebApplicationFactory, Playwright |
| Local infrastructure | Docker Compose, Mailpit (catches all mail), Prometheus and Grafana (optional) |

## Run it

You need:
- the [.NET SDK](https://dotnet.microsoft.com/download) 10.0.400 or later in the 10.0 line, today 10.0.405 (`global.json`; the 10.0.3xx band is out of
  support);
- [Node.js](https://nodejs.org/) 22.22.3+ or 24.15+;
- Docker.

After cloning, install the secret-check hook once: `bash scripts/install-hooks.sh`.

**Everything in Docker:**

```bash
docker compose --profile app --profile web up -d --build   # http://localhost:8088
docker compose --profile app --profile web down            # add -v to delete the data
```

This starts:
- PostgreSQL, Redis and Mailpit (<http://127.0.0.1:8025>, where all mail goes);
- the API on <http://localhost:5080>, the Worker and the demo target;
- the built web client on port 8088.

All ports are bound to 127.0.0.1. Defaults work without configuration. To change ports or passwords, copy `.env.example` to
`.env`. Add `--profile observability` for Prometheus (port 9090) and Grafana (port 3000).

**For development** (hot reload, Swagger UI at `/swagger`):

```bash
docker compose up -d                          # PostgreSQL, Redis, Mailpit only
dotnet run --project src/Pingra.Api           # http://localhost:5080, applies migrations in Development
dotnet run --project src/Pingra.Worker        # health on http://localhost:5081/health/ready
dotnet run --project src/Pingra.DemoTarget    # http://localhost:5090, an endpoint that fails on demand
cd web && npm ci && npm start                 # http://localhost:4200, proxies /api to port 5080
```

Register an account, open the confirmation link in Mailpit, and sign in.

With an existing `pingra` volume from before phase 6, create the application login once (see
[Database roles](docs/operations.md#database-roles)).

Configuration, secrets, migrations and database roles: [docs/operations.md](docs/operations.md).

## Demo

`Pingra.DemoTarget` is a small API that fails on demand. It has no authentication, so never expose it. With the stack running:

1. Create a monitor for `http://localhost:5090/ok`, or `http://demo-target:8080/ok` in Docker, with 2 failures until down and
   2 successes until up. It becomes **Up** within seconds.
2. `curl -X POST http://localhost:5090/control/fail` and press **Check now** twice, ten seconds apart. The monitor goes
   **Down**, an incident opens, and the alert email is in Mailpit.
3. `curl -X POST http://localhost:5090/control/recover` and check twice again. The incident resolves and the second email
   arrives.

Run a request, then turn it into a monitor (Owner, Admin or Member, with `dotnet run`):

1. Open **Requests**, keep `GET`, enter `http://localhost:5090/ok` and press **Send** (or Ctrl+Enter). The answer shows
   `200 OK`, the time, the size and the body as text. The run is now at the top of **History**.
2. Press **Create monitor**. The dialog lists what the monitor gets (method, URL, headers) and what it does not. Choose an
   interval and confirm. The page links to the new monitor, which becomes **Up**.

[docs/demo.md](docs/demo.md) has four longer walkthroughs:
- the request runner: secrets that the history does not keep, a blocked address, Copy as curl, and the same with `curl.exe` in
  PowerShell;
- a webhook with a valid signature, a receiver that fails, and the retries;
- a status page that changes as soon as an incident opens;
- the caching headers of the public endpoint.

## Using Pingra from code

An Owner or Admin creates an API key on the **API keys** page, chooses its scopes and an optional expiry, and copies the key,
which is shown once:

```bash
curl -s http://localhost:5080/api/v1/organizations/$ORG/monitors -H "Authorization: Bearer $KEY"   # or -H "X-Api-Key: $KEY"
```

Keys work only on monitors, results, charts and incidents.
- Each key may make 120 requests per minute.
- All keys of an organization share the limit of its plan (Free 60, Pro 600 per minute).
- Walkthrough: [docs/api.md](docs/api.md). Contract: [docs/openapi/public-v1.json](docs/openapi/public-v1.json).
- Webhook format and signature checking, with tested examples: [docs/webhooks.md](docs/webhooks.md).

## Tests

```bash
dotnet test                          # all .NET tests; needs Docker for Testcontainers
cd web && npm test                   # Angular unit tests in headless Chromium
cd web && npm run build              # production build
node scripts/check-docs.mjs          # links, ADR index, diagrams, data model (tests: scripts/test-check-docs.mjs)
bash scripts/check-secrets.sh --all  # no secrets in tracked files (--history: in every commit)
```

- **Integration tests:** they run against real PostgreSQL and Redis containers.
  - The application connects as the restricted role, under row level security, as in production.
  - Each test gets a database of its own from `PostgresFixture.NewTestDatabaseAsync`, which is dropped after the test, also a failed
    one; a guard test refuses any other way to create one.
  - Concurrency is tested on the real database: parallel claims of monitors and deliveries, parallel sign-ups and password
    resets.
  - Shared test vectors keep the .NET and TypeScript parsers of the expected-status grammar in step, and the webhook signature
    examples in the docs are run against the same vectors.
- **Mutation checks:** many behaviours were checked by hand by breaking the code on purpose and seeing a test fail. This is not
  an automated mutation-testing run.
- **More, by hand:**
  - `npm run smoke` in `web/` runs a scripted flow in Chromium against the running stack;
  - `node e2e/headers.mjs` checks the CSP of the served client;
  - `bash scripts/app-profile-smoke.sh` starts the stack in Production with throwaway keys;
  - [docs/scale-check.md](docs/scale-check.md) measures the main queries on 360,000 results.

The first web test run needs Chromium: `cd web && npx playwright install chromium`.

**CI** ([.github/workflows](.github/workflows)) runs:
- the build and all tests;
- the web tests, build and header check;
- the Docker images;
- the secret check;
- vulnerable-package checks, Dependabot and CodeQL ([docs/supply-chain.md](docs/supply-chain.md)).

## Known limitations

- **Not hosted, not load-tested.** The scale check measures queries on 360,000 rows. It does not measure throughput with
  real traffic.
- **No demo seeder.** A new organization has empty charts until checks have run.
- **Rate limits behind a proxy:** they are per client address. Behind a reverse proxy, set `ReverseProxy__Enabled=true` and the
  proxy's address, or all visitors share one bucket.
- **Rate limits without Redis:** each API instance limits on its own, so N instances allow up to N times the limit
  ([ADR 0019](docs/adr/0019-rate-limiting-with-gcra-on-redis.md)).
- **Lockout as a weapon:** anyone who knows an address can lock that account for 15 minutes with 5 wrong passwords.
- **Alert order and isolation:** alerts are sent at least once and in no guaranteed order. One organization with slow webhooks
  can delay the alerts of others.
- **Estimates:** percentiles from rollups are estimates from a fixed histogram. Long charts are up to one rollup run
  behind ([ADR 0014](docs/adr/0014-rollups-with-a-fixed-latency-histogram.md)).
- **Status page delays:** resuming or deleting a monitor shows on a public status page only after the cache lifetime (30 s).
  Incidents and pauses show at once.
- **Faults of Pingra** (an internal error, a secret that cannot be decrypted) are recorded but change no state. A monitor that
  cannot be checked keeps its last state.
- **Auth emails** are queued in memory and lost if the API crashes. Alerts use the outbox.
- **Refresh:** only the pages of a monitor and of an incident refresh themselves.
- **Plans** have no payment: a platform admin assigns them. The platform admin flag itself is granted with SQL, on purpose
  without an endpoint ([docs/operations.md](docs/operations.md#platform-admins)).
- **The Worker heartbeat** shows that a worker runs and reaches the database, not that every loop makes progress. The metrics
  show that ([docs/observability.md](docs/observability.md)).
- **Session design:** its remaining risks are listed in [ADR 0008](docs/adr/0008-refresh-token-cookie.md). SSRF risks:
  [docs/ssrf.md](docs/ssrf.md).

## What I would do next

1. **A load test** with real traffic against the Compose stack, for example with k6: checks per second per worker, outbox
   throughput, API latency under the rate limits. Then size the defaults (concurrency, poll intervals, pool sizes) from the
   results instead of from reasoning.
2. **A demo seeder:** one organization, a month of synthetic history, a few incidents and a status page, so a demo starts with
   full charts.
3. **Fairness in the outbox:** limit deliveries per organization in a round, so one tenant's slow webhooks cannot hold up the
   others.
4. **Time partitions for `check_results`**, once retention by batched deletes stops keeping up
   ([ADR 0015](docs/adr/0015-retention-with-batched-deletes.md) says when).
5. **Live updates** of monitor pages over SignalR instead of polling, and Playwright end-to-end tests in CI on every change.
6. **Alert rules in Prometheus** for the metrics that already exist (outbox age, check start delay, rollup lag, missing
   heartbeat).

## Project layout

```
src/
  Pingra.Domain/          entities, value objects and rules; no dependencies
  Pingra.Application/     one class per use case and the interfaces it needs
  Pingra.Infrastructure/  EF Core and PostgreSQL, Redis, email, HTTP checks, health, telemetry
  Pingra.Api/             REST API host
  Pingra.Worker/          background host: checks, alerts, rollups, retention, heartbeat
  Pingra.DemoTarget/      demo API that fails on demand
tests/                    Domain, Application and Integration tests; shared test vectors
web/                      Angular client; e2e/ holds the smoke flow and the header check
docs/                     specification, ADRs, architecture, operations, observability, API, webhooks, SSRF
deploy/                   PostgreSQL init script, Prometheus and Grafana configuration
docker/                   Dockerfiles and the nginx configuration of the web client
scripts/                  secret, dependency and docs checks; smoke test of the app profile
```

Roles and permissions: [docs/role-matrix.md](docs/role-matrix.md). Engineering standards:
[docs/engineering-standards.md](docs/engineering-standards.md).
