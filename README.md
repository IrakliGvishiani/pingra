# Pingra

Pingra is an uptime and API monitoring platform ("UptimeRobot with developer features"). Teams register HTTP
endpoints, Pingra checks them on a schedule from background workers, tracks response times and uptime, opens
incidents when something breaks, sends alerts (email, signed webhooks) and can publish a public status page.

This is a portfolio project that shows production-style backend engineering: background workers, scheduling
with database leases, a transactional outbox, multi-tenancy, time-series data, API keys and rate limiting, and
SSRF-safe outbound requests. The full specification is in [docs/spec.md](docs/spec.md).

> **Status: phase 4.** Monitors check themselves and open incidents, and the Worker sends alerts by email and signed webhook
> ([docs/webhooks.md](docs/webhooks.md)). Rollups, retention and status pages follow.

## Tech stack

| Area | Technology |
|---|---|
| Backend | .NET 10, ASP.NET Core minimal APIs, EF Core 10 with Npgsql, Serilog |
| Data | PostgreSQL 19, Redis 8 |
| Web | Angular 22 (standalone components, signals, zoneless), Angular Material 3, SCSS, Vitest in headless Chromium |
| Local infrastructure | Docker Compose, Mailpit (SMTP catch-all) |
| Tests | xUnit v3 on Microsoft.Testing.Platform, Testcontainers, WebApplicationFactory |

## Prerequisites

- [.NET SDK 10.0.302](https://dotnet.microsoft.com/download) or a later 10.0 feature band (see `global.json`)
- [Node.js](https://nodejs.org/) 22.22.3+ or 24.15+ (required by Angular CLI 22)
  (`.nvmrc` pins the major version; `engines` in `web/package.json` states the supported range. Node 22 reaches end of
  life in April 2027)
- Docker (Docker Desktop on Windows/macOS)

After cloning, install the local secret-check hook once:

```bash
bash scripts/install-hooks.sh
```

## Run locally

### 1. Infrastructure (PostgreSQL, Redis, Mailpit)

```bash
docker compose up -d        # starts only the infrastructure
docker compose ps           # all three should become "healthy"
```

Defaults work out of the box. To change ports or credentials, copy `.env.example` to `.env` (git-ignored).

| Service | Address (127.0.0.1 only) |
|---|---|
| PostgreSQL | `127.0.0.1:5433`, database/user `pingra` |
| Redis | `127.0.0.1:6380` |
| Mailpit SMTP / web UI | `127.0.0.1:1025` / <http://127.0.0.1:8025> |

### 2. API and Worker with `dotnet run`

```bash
dotnet run --project src/Pingra.Api        # http://localhost:5080
dotnet run --project src/Pingra.Worker     # checks due monitors (needs the database of step 1, migrated by the API)
dotnet run --project src/Pingra.DemoTarget # http://localhost:5090 (optional)
```

The API applies pending migrations at startup when `Database:ApplyMigrationsOnStartup` is true (set in the
Development settings and in the compose "app" profile, off everywhere else). Useful URLs:

- <http://localhost:5080/health/live>: process is up
- <http://localhost:5080/health/ready>: PostgreSQL and Redis are reachable
- <http://localhost:5080/swagger>: Swagger UI (Development only)

The Development settings (`src/Pingra.Api/appsettings.Development.json`) match the compose defaults. If you
changed `POSTGRES_PASSWORD` in `.env`, set the connection string with user secrets instead of editing files:

```bash
dotnet user-secrets --project src/Pingra.Api set Database:ConnectionString "Host=127.0.0.1;Port=5433;Database=pingra;Username=pingra;Password=<your-password>"
```

### 3. Web client

```bash
cd web
npm ci
npm start                    # http://localhost:4200
```

The dev server proxies `/health` and `/api` to the API on port 5080 (`web/proxy.conf.json`). Register an
account, open the link in Mailpit, and sign in. `/api-status` shows whether the API can be reached.

### Everything in Docker

```bash
docker compose --profile app up -d --build   # infrastructure + api, worker, demo-target
docker compose --profile app --profile web up -d --build   # also the built web client behind nginx: http://localhost:8088
docker compose --profile app down            # stop everything (add -v to delete data volumes)
```

The containers use the same ports as `dotnet run` (API 5080, DemoTarget 5090), so run one or the other.

### Demo target

> [!WARNING]
> **The control endpoints of DemoTarget are unauthenticated. Never expose DemoTarget publicly.** Anyone who can
> reach it can switch it to failing or keep connections busy with `/slow`. Compose binds it to 127.0.0.1 only.

`Pingra.DemoTarget` is a tiny API with controllable failures for demos and tests. It never calls other hosts.

| Endpoint | Behaviour |
|---|---|
| `GET /ok`, `GET /health` | 200 |
| `GET /slow?ms=1500` | waits, then 200 (0 to 30000 ms) |
| `GET /flaky?rate=0.3` | 500 with the given probability |
| `GET /status/{code}` | answers with that status code (200 to 599) |
| `POST /control/fail` / `POST /control/recover` | switch all endpoints above to 503 and back |
| `GET /control/state` | current switch state |
| `POST /webhook-sink` | receives webhooks: 204 with a valid signature, 401 without (`Sink:Secret`, tolerance 5 minutes) |
| `GET /webhook-sink` | the last 50 received webhooks, the newest first, with `signatureValid` and the answer |
| `POST /control/sink-fail?count=N` | the next N webhooks are answered with 500 (0 ends it) |

### Demo: watch a monitor fail and recover

With `dotnet run` (infrastructure, API, Worker, DemoTarget on port 5090, and `npm start`), or with everything in Docker:

1. Create a monitor with the URL `http://localhost:5090/ok` (in Docker: `http://demo-target:8080/ok`), under Advanced 2 failures
   until down and 2 successes until up. It becomes **Up** within a few seconds.
2. Break the target: `curl -X POST http://localhost:5090/control/fail`
3. Press **Check now** twice, at least ten seconds apart (or wait for the interval). The first failed check changes nothing, the
   second one takes the monitor **Down**. The chart marks both, and the table shows status 503.
4. Repair it: `curl -X POST http://localhost:5090/control/recover`, and check twice again. The monitor is **Up**.

### Demo: an incident from start to end

Works the same with `dotnet run` (DemoTarget is `http://localhost:5090`) and in Docker (for the Worker it is `http://demo-target:8080`).

1. **Plan.** The Free plan has one channel. For two, move your organization to the Pro plan:
   `docker compose exec postgres psql -U pingra -d pingra -c "UPDATE organizations SET plan_id = (SELECT id FROM plans WHERE name = 'Pro') WHERE slug = '<slug>'"`
2. **Email channel.** Channels, New channel, type Email, your own member address.
3. **Webhook channel.** Type Webhook, URL `http://localhost:5090/webhook-sink` (in Docker `http://demo-target:8080/webhook-sink`). Copy
   the signing secret: it is shown only once.
4. **Give the secret to the receiver** and restart it:
   set the environment variable `Sink__Secret` and start DemoTarget again (PowerShell: `$env:Sink__Secret = "<secret>"`), or in Docker set
   `SINK_SECRET` and run `docker compose --profile app up -d --no-deps demo-target`. With a wrong secret it answers 401, and the message is tried again later.
   Press **Send test**: the channel shows "Delivered", and `curl http://localhost:5090/webhook-sink` shows the message with
   `"signatureValid": true`.
5. **Monitor.** Create one for `http://localhost:5090/ok` (in Docker `http://demo-target:8080/ok`) with 2 failures until down and 2
   successes until up. It becomes Up.
6. **Break it:** `curl -X POST http://localhost:5090/control/fail`. Press Check now twice, ten seconds apart. The monitor shows a red banner with
   a link to the incident, the email is in Mailpit (<http://127.0.0.1:8025>), and the webhook is in the sink.
7. **Make the receiver fail:** `curl -X POST "http://localhost:5090/control/sink-fail?count=2"`
8. **Repair the target:** `curl -X POST http://localhost:5090/control/recover`, and check twice. The incident resolves and the second email arrives. The
   webhook is answered with 500, and the incident page says when it is tried again: after 30 seconds, then after 2 minutes. Then it arrives,
   with the same delivery id and a new signature.

Checks reach private addresses only for `localhost` and `demo-target`, and only in Development. In compose the Worker may reach
`demo-target` and nothing else.

### Demo: publish a status page and open it logged out

1. Create a monitor for `http://localhost:5090/ok` (in Docker `http://demo-target:8080/ok`) and wait until it is Up.
2. **Status pages**, **New status page**: address `acme-demo`, a title, tick the monitor and give it a public name such as
   "Website". Save, open it again with **Edit**, and press **Publish**.
3. **Open the public page** opens `http://localhost:4200/status/acme-demo` in a new tab. To see it as a visitor, open the same
   address in a private window: no sign-in, no application menu, and no call to `/api/v1/auth/refresh` in the network tab.
   The page shows "All systems operational", the monitor under its public name and 90 daily bars (hover or focus a bar).
4. Break the target (`curl -X POST http://localhost:5090/control/fail`, then Check now twice). As soon as the incident opens,
   the Worker tells the API cache (in Redis), so the next request gets the new state; a reload of the browser shows "Some systems
   are down" and an ongoing incident at most 30 seconds later (browser cache). Without that signal, for example when Redis was
   down for a moment, the server cache expires after 30 seconds (ADR 0016).
5. The API side: `curl -i http://localhost:5080/api/v1/public/status/acme-demo` shows `Cache-Control: public, max-age=30`, an
   `ETag`, no `Set-Cookie`; the same request with `-H 'If-None-Match: <etag>'` answers `304`.
6. **Unpublish**: the public address answers 404 at once, exactly like `http://localhost:5080/api/v1/public/status/no-such-page`.

## Using Pingra from code

Programs (CI pipelines, deploy scripts) use **API keys** of an organization. An Owner or Admin creates one on the **API keys** page
(or with `POST /api/v1/organizations/{orgId}/api-keys`), picks its scopes (`monitors:read`, `monitors:write`, `results:read`,
`incidents:read`) and an optional expiry, and copies the key, which is shown once. Then:

```bash
curl -s http://localhost:5080/api/v1/organizations/$ORG/monitors -H "Authorization: Bearer $KEY"   # or -H "X-Api-Key: $KEY"
```

Keys work only on monitors, results, charts and incidents; never on accounts, members, invitations, keys, channels or status
pages. Each key may make 120 requests per minute, and all keys of an organization share the plan limit (Free 60, Pro 600); beyond
that the API answers `429` with `Retry-After`. Walkthrough with curl examples: [docs/api.md](docs/api.md). Contract (OpenAPI):
[docs/openapi/public-v1.json](docs/openapi/public-v1.json), pinned by a snapshot test.

## Tests

```bash
dotnet test                       # all .NET tests; needs Docker for the Testcontainers tests
cd web && npm test                # Angular unit tests in headless Chromium
cd web && npm run build           # production build
cd web && npm run smoke           # scripted flow in Chromium; needs infrastructure, API, Worker, DemoTarget and `npm start`, see the top of the file
node scripts/check-webhook-docs.mjs # the Node example of docs/webhooks.md with the shared signature vectors
bash scripts/app-profile-smoke.sh   # the app profile in Production with throwaway keys; own compose project and ports
```

`tests/shared` holds what both sides use: the test vectors of the expected-status grammar are read by the .NET and the web
tests, so the two parsers cannot drift apart. The signature vectors of webhooks are read by the .NET tests and by both examples in
[docs/webhooks.md](docs/webhooks.md).

At the end of phase 4: 745 domain, 155 application and 1194 integration tests (.NET, 2094 together) and 629 web tests.

The first web test run needs Playwright's Chromium: `cd web && npx playwright install chromium`.
`global.json` switches `dotnet test` to Microsoft.Testing.Platform; run one project with
`dotnet test --project tests/Pingra.Integration.Tests`.

## Database migrations

Migrations live in `src/Pingra.Infrastructure/Persistence/Migrations` and are created with the local
`dotnet-ef` tool (`.config/dotnet-tools.json`).

```bash
dotnet tool restore

# Create a migration (no database needed)
dotnet ef migrations add <Name> \
  --project src/Pingra.Infrastructure --startup-project src/Pingra.Api \
  --output-dir Persistence/Migrations

# Apply migrations (the API also does this when Database:ApplyMigrationsOnStartup is true)
export Database__ConnectionString="Host=127.0.0.1;Port=5433;Database=pingra;Username=pingra;Password=pingra_dev_change_me"
dotnet ef database update --project src/Pingra.Infrastructure --startup-project src/Pingra.Api

# List migrations and whether they are applied
dotnet ef migrations list --project src/Pingra.Infrastructure --startup-project src/Pingra.Api
```

With `Database:ApplyMigrationsOnStartup` off (the default), run `database update` (or a migration bundle)
as an explicit deployment step. A test fails if the model has changes without a migration.

### Database roles

The API and the Worker connect as a login in the role `pingra_app`, which owns nothing, so row level security keeps every
query inside its tenant ([ADR 0020](docs/adr/0020-row-level-security.md)). Migrations run as the owner of the tables:

- `Database:ConnectionString`: the application login (Compose: `PINGRA_APP_DB_USER` / `PINGRA_APP_DB_PASSWORD`).
- `Database:MigrationConnectionString`: the owner (Compose: `POSTGRES_USER`). Empty: migrations use `ConnectionString`.

Compose creates the login when the PostgreSQL volume is new (`deploy/postgres/10-app-role.sh`). For a volume that already
exists, create it once (the migration creates `pingra_app` and its privileges):

```bash
docker compose exec postgres psql -U pingra -d pingra -c "CREATE ROLE pingra_app NOLOGIN" # skip if it exists
docker compose exec postgres psql -U pingra -d pingra \n  -c "CREATE ROLE pingra_app_user LOGIN IN ROLE pingra_app PASSWORD '<the value of PINGRA_APP_DB_PASSWORD>'"
```

`dotnet run` with `appsettings.Development.json` still connects as the owner: it works, without the protection of the
policies.

## Configuration and secrets

- Options classes bind the `Database`, `Redis`, `Jwt`, `Auth`, `Email`, `Web`, `Checks`, `Alerts`, `Worker`, `PublicStatus` and `RateLimiting` sections and are validated at startup.
- Environment variables override files (for example `Database__ConnectionString`).
- `.env.example` is committed, `.env` is ignored. No real secrets are stored in the repository; local
  defaults are obvious placeholders containing `change_me`.
- **Placeholders are for local use only.** Outside the Development environment the API and the Worker refuse to
  start while any value in the `Database`, `Redis`, `Jwt`, `Email`, `Secrets` or `ConnectionStrings` sections contains a
  placeholder (`change_me`, `change-me`, `changeme`). `Jwt:SigningKey` must be at least 32 bytes everywhere.
- **Encryption of stored secrets** ([ADR 0010](docs/adr/0010-secret-encryption.md)): API and Worker both need
  `Secrets__Encryption__ActiveKeyId` and `Secrets__Encryption__Keys__<id>` (base64 of 32 random bytes, for example from
  `openssl rand -base64 32`). Compose passes `k1` and `k2` on (see `.env.example`). Losing the key loses the stored secrets.
  Development has a committed placeholder key.
- **Alerts**: the Worker needs the same `Email` settings as the API, and `Web:BaseUrl` for the links. `Alerts:PollInterval` (1 s),
  `Alerts:MaxConcurrency` (10 per process), `Alerts:SendTimeout` (20 s), `Alerts:LeaseMargin` (30 s), `Alerts:WebhookTimeout` (10 s),
  `Alerts:ShutdownGracePeriod` (20 s), `Alerts:RetryDelays` (30 s, 2 min, 10 min, 1 h, 6 h; there is one attempt more than delays).
  Delivery is at least once ([ADR 0013](docs/adr/0013-outbox-delivery-and-webhook-signing.md)).
- **Redis**: API and Worker both need `Redis:ConnectionString`; `Redis:KeyPrefix` (`pingra:`) separates deployments that share one
  Redis. The Worker uses Redis only to tell status pages that an incident opened or closed. In Redis there is nothing that
  cannot be lost: the cache and rate limits fall back when it is down (ADR 0016, ADR 0019).
- **Rate limits** ([ADR 0019](docs/adr/0019-rate-limiting-with-gcra-on-redis.md)): `RateLimiting:AuthPerMinute` (20 per address for
  sign-in, registration, token and invitation endpoints, and for failed API keys), `RateLimiting:PublicStatusPerMinute` (120 per
  address), `RateLimiting:ApiKeyPerMinute` (120 per key); all keys of an organization also share the plan limit (Free 60, Pro 600
  per minute). Every other signed-in request: `RateLimiting:UserPerMinute` (600 per user). `RateLimiting:KeyPrefix` (`pingra:rl:`).
- **Web client in production** ([ADR 0021](docs/adr/0021-web-security-headers-and-same-origin.md)): `docker/web.Dockerfile` serves the
  built client with nginx and a strict Content Security Policy, and passes `/api/` to the API (`PINGRA_API_UPSTREAM`), so there is one
  origin and no CORS. Behind TLS, add HSTS at the edge. Check the headers: `cd web && WEB_URL=http://127.0.0.1:8088 node e2e/headers.mjs`.
- **Reverse proxy** (off by default): `ReverseProxy:Enabled`, `ReverseProxy:TrustedProxies`, `ReverseProxy:TrustedNetworks` (CIDR, never
  `/0`), `ReverseProxy:Hops` (1). Only `X-Forwarded-For` from those proxies is believed ([ADR 0019](docs/adr/0019-rate-limiting-with-gcra-on-redis.md)).
- **Rollups and retention**: the Worker rolls up results every minute (`Worker:Rollups:Interval`) and deletes old rows every hour
  (`Worker:Retention:Interval`). Ages, batch sizes and a dry run: [docs/retention.md](docs/retention.md).
- **Check runner**: `Checks:PollInterval` (1 s), `Checks:MaxConcurrency` (10 per process), `Checks:ShutdownGracePeriod` (20 s),
  `Checks:AddressConnectTimeout` (5 s). Any number of workers can run; their clocks must differ by less than 10 s
  ([ADR 0003](docs/adr/0003-scheduling-with-database-leases.md)).
- **Private hosts.** Checks connect to public addresses only, and not to ports of mail, database and similar
  services (`Checks:BlockedPorts`). `Checks:AllowedPrivateHosts` names the exceptions for the demo
  (Development: `localhost` and `demo-target`). Outside Development API and Worker refuse to start with anything but `demo-target`.
  What the guard does and does not protect: [docs/ssrf.md](docs/ssrf.md).
- **Stored secret headers belong to an origin.** When the scheme, host or port of a monitor's URL changes, every secret
  header needs its value again, otherwise the API answers 400 with `secret_header_value_required` (also when `headers` is
  not sent). A `headers` list without the secret deletes it, which is allowed. Changing only the path or the query keeps
  stored secrets.
- `scripts/check-secrets.sh` blocks commits containing passwords, connection-string passwords, JWTs, API keys,
  private keys or a tracked `.env` file (pre-commit hook locally, `--all` in CI).

## Known limitations

- Rate limits are per client address (ADR 0019). Behind a reverse proxy, set `ReverseProxy__Enabled=true` and the proxy in
  `ReverseProxy__TrustedProxies__0` (or a network in `ReverseProxy__TrustedNetworks__0`); otherwise all visitors share the
  proxy's address. When Redis is down each API instance limits on its own, so with N instances a client can make up to N times
  the limit.
- Resuming or deleting a monitor shows on a public status page only after the cache lifetime (30 seconds); incidents and
  pauses show at once (ADR 0016).
- An account whose address is known can be locked for 15 minutes at a time.
- A monitor that was already down before phase 4 recovers without an incident and without a message.
- Alerts are sent at least once and in no guaranteed order. One organization with slow webhooks can delay those of others.
- Charts of a monitor read raw results only for short and recent periods; longer ones and the Overview read rollups, which are
  up to one rollup run behind (docs/spec.md, 6.5). Percentiles from rollups are estimates (ADR 0014).
- Faults of Pingra (`InternalError`, and `ConfigurationError` when a stored secret cannot be read) are listed as failed results, but they
  change no state and are not part of the uptime. A monitor that cannot be checked therefore keeps its last state.
- A check on request that arrives while the monitor is being checked does not lead to a second check.
- Only the pages of a monitor and of an incident refresh themselves. The lists and the overview are as old as their last load.
- Test messages to a channel are kept until the channel or the organization is deleted. Only the newest one is shown.
- The smoke flow needs a command that moves its organization to the Pro plan, because plans cannot be changed through the API.
- Auth emails are queued in memory and lost when the process crashes. Alerts use the outbox, auth
  emails do not.
- Unconfirmed accounts are not purged yet.
- `POST /api/v1/invitations/preview` is anonymous: whoever holds an invitation link sees the organization name, the role
  and a masked address.
- The URL of a monitor is checked for its syntax only when it is saved. The SSRF guard works when a connection is opened. Any
  public address and port can be checked; residual risks are listed in [docs/ssrf.md](docs/ssrf.md).
- All residual risks of the session design are listed in [ADR 0008](docs/adr/0008-refresh-token-cookie.md).

## Project layout

```
src/
  Pingra.Domain/           entities and rules (no dependencies)
  Pingra.Application/      one class per use case, and the interfaces they need (depends on Domain)
  Pingra.Infrastructure/   EF Core/Npgsql, Redis, health checks (depends on Application)
  Pingra.Api/              REST API host
  Pingra.Worker/           background host: CheckRunner, AlertDispatcher, Rollups, Retention
  Pingra.DemoTarget/       standalone demo API with controllable failures
tests/
  Pingra.Domain.Tests/  Pingra.Application.Tests/  Pingra.Integration.Tests/
web/                       Angular application
docs/                      specification and ADRs (docs/adr)
docker/                    Dockerfiles
scripts/                   secret check and hook installer
docker-compose.yml  Pingra.sln  Directory.Build.props  Directory.Packages.props  global.json
```

## Architecture decisions

| ADR | Decision |
|---|---|
| [0001](docs/adr/0001-monorepo.md) | Monorepo |
| [0002](docs/adr/0002-postgresql.md) | PostgreSQL |
| [0003](docs/adr/0003-scheduling-with-database-leases.md) | Scheduling with database leases and `SKIP LOCKED` |
| [0004](docs/adr/0004-outbox-for-alerts.md) | Transactional outbox for alerts |
| [0005](docs/adr/0005-modular-monolith.md) | Modular monolith |
| [0006](docs/adr/0006-multi-tenancy.md) | Multi-tenancy with a shared schema |
| [0007](docs/adr/0007-uuidv7-and-timestamptz.md) | UUIDv7 ids and `timestamptz` |
| [0008](docs/adr/0008-refresh-token-cookie.md) | Rotating refresh token in an HttpOnly cookie |
| [0009](docs/adr/0009-engineering-standards.md) | Engineering standards: pragmatic OOP and SOLID |
| [0010](docs/adr/0010-secret-encryption.md) | Single-layer AES-256-GCM with versioned keys for stored secrets |
| [0011](docs/adr/0011-one-class-per-use-case.md) | One class per use case, no mediator |
| [0012](docs/adr/0012-check-execution.md) | Check execution and the SSRF defense |
| [0013](docs/adr/0013-outbox-delivery-and-webhook-signing.md) | Outbox delivery semantics and webhook signing |
| [0014](docs/adr/0014-rollups-with-a-fixed-latency-histogram.md) | Rollups with a fixed latency histogram |
| [0015](docs/adr/0015-retention-with-batched-deletes.md) | Retention with batched deletes, not time partitions |
| [0016](docs/adr/0016-caching-and-abuse-protection-of-public-status-pages.md) | Caching and abuse protection of public status pages |
| [0017](docs/adr/0017-public-status-read-model-and-narrow-tenant-bypass.md) | A public read model for status pages and one narrow tenant bypass |

Roles and permissions: [docs/role-matrix.md](docs/role-matrix.md).
Engineering standards: [docs/engineering-standards.md](docs/engineering-standards.md).
