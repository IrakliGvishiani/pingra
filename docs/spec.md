# Pingra: specification

Pingra is a simplified uptime and API monitoring platform ("UptimeRobot with developer features").
Teams register HTTP endpoints, Pingra checks them on a schedule from background workers, tracks response times and
uptime, opens incidents when something breaks, sends alerts, and can publish a public status page.

Working name: **Pingra**. Repository: one monorepo (backend, worker, web client, docs).

---

## 1. Goals and non-goals

**Goals**
- Show production-style backend engineering: background workers, scheduling, distributed safety, multi-tenancy,
  time-series data, API keys and rate limiting, security of server-side outbound requests (SSRF).
- Be demoable on a laptop with `docker compose --profile app up -d --build`, without any hosting (see section 11).
- Be well documented (ADRs, C4 diagrams, README) and well tested (including concurrency tests on a real PostgreSQL).

**Non-goals**
- Not a metrics/log collector (no agents, no Prometheus-style scraping). Pingra only checks from the outside.
- Not a full Postman: no request collections, scripting, environments or visual test builder. A small request runner (one
  request at a time, section 6.12) was added in the request-runner phase; it is the exception, not a step towards a Postman.
- No real payment processing in the MVP. Plans are assigned by a platform admin.
- Single region in the MVP (the data model keeps a `worker_id` so regions can be added later).

## 2. Users and key scenarios

Roles inside an organization: **Owner**, **Admin**, **Member**, **Viewer**. A separate **platform admin** flag exists for operating the system.

1. A developer signs up, creates an organization (workspace) and invites teammates.
2. They add a monitor: URL, method, headers, expected status code, maximum response time, optional "body contains" check, interval.
3. Workers check it on schedule and store every result.
4. After N consecutive failures an **incident** opens and an alert is sent (email and/or signed webhook). After M consecutive successes it resolves.
5. The team sees uptime %, average and p95 response time, graphs and incident history.
6. They publish a **public status page** for chosen monitors.
7. A CI pipeline creates and reads monitors through the **API** with an **API key**.

## 3. Scope

**MVP (phases 0 to 5)**: accounts and organizations, monitors with plan limits, the check engine, incidents and alerts, analytics and status page.
**Complete (phases 6 to 7)**: API keys, rate limiting, hardening (SSRF, row-level security, observability).
**Stretch (phase 8)**: live dashboard with SignalR, table partitioning, Playwright end-to-end tests, simulated billing.

## 4. Architecture

```
Angular web client ──HTTPS/JSON──► Pingra.Api ─────────► PostgreSQL
                                      │                      ▲
                                      ▼                      │
                                    Redis ◄──────────── Pingra.Worker (1..N instances)
                                (rate limits, cache,           │
                                 locks, pub/sub)               ▼
                                                      monitored endpoints (outbound HTTP)
```

- **Pingra.Api**: REST API, authentication, tenant resolution, plan limits, rate limiting.
- **Pingra.Worker**: three hosted loops, scalable to many instances:
  1. *Check runner*: claims due monitors, performs the HTTP check, stores the result, updates incident state.
  2. *Alert dispatcher*: delivers pending alert rows from the outbox (email, webhook) with retries.
  3. *Maintenance*: hourly/daily rollups and retention clean-up, guarded by a distributed lock so only one instance runs it.
- **PostgreSQL**: source of truth. **Redis**: rate limiting, cache of public status pages (in phase 5 an in-process cache and limiter, ADR 0016), distributed lock, later SignalR backplane.
- **Pingra.DemoTarget**: tiny API with controllable failure modes used for demos and tests.

Clean Architecture again: `Domain` (no dependencies), `Application` (one class per use case, role interfaces; no mediator, see ADR 0011), `Infrastructure` (EF Core/Npgsql, Redis, HTTP, email), `Api` and `Worker` (hosts).

### Decisions (to be recorded as ADRs in `docs/adr/`)

| # | Decision | Why |
|---|---|---|
| 1 | Monorepo | One CI, one README, atomic changes across API and web |
| 2 | PostgreSQL (not SQL Server) | `FOR UPDATE SKIP LOCKED`, `percentile_cont`, `jsonb`, RLS, partitioning; also a new skill |
| 3 | Scheduling with database leases (`SKIP LOCKED`), not a message broker | Transactional, no extra moving part, survives worker crashes through lease expiry |
| 4 | Alert delivery through a transactional **outbox** table | An incident and its alert rows commit atomically; retries are safe |
| 5 | Modular monolith, not microservices | Same reasons as FinCore: one transaction boundary, small team |
| 6 | Shared database, shared schema, `organization_id` on tenant tables, EF global query filters, PostgreSQL RLS as defense in depth | Simple and safe; isolation is tested |
| 7 | UUIDv7 primary keys (`Guid.CreateVersion7()`), `timestamptz` everywhere | Index locality, no time-zone ambiguity |
| 8 | Refresh token in an HttpOnly, SameSite cookie (web and API share one origin through a proxy) | Closes the known token-storage gap of FinCore |
| 9 | Engineering standards: pragmatic OOP and SOLID | Code that is simple to change and to test, without speculative abstractions |
| 10 | Monitor secrets (header values) encrypted at rest | ASP.NET Data Protection or AES-GCM with a key from configuration |
| 11 | One class per use case, no mediator | Small files with visible dependencies; endpoints call use cases directly |

## 5. Data model (PostgreSQL)

Identity tables come from ASP.NET Core Identity. Enums are stored as text. All tenant tables carry `organization_id`.

```mermaid
erDiagram
    ORGANIZATIONS ||--o{ ORGANIZATION_MEMBERS : has
    USERS ||--o{ ORGANIZATION_MEMBERS : joins
    PLANS ||--o{ ORGANIZATIONS : limits
    ORGANIZATIONS ||--o{ MONITORS : owns
    MONITORS ||--o{ CHECK_RESULTS : produces
    MONITORS ||--o{ CHECK_ROLLUPS : aggregates
    MONITORS ||--o{ INCIDENTS : opens
    ORGANIZATIONS ||--o{ ALERT_CHANNELS : configures
    MONITORS }o--o{ ALERT_CHANNELS : notifies
    INCIDENTS ||--o{ ALERT_DELIVERIES : triggers
    ALERT_CHANNELS ||--o{ ALERT_DELIVERIES : "delivers via"
    ORGANIZATIONS ||--o{ API_KEYS : issues
    ORGANIZATIONS ||--o{ STATUS_PAGES : publishes
    STATUS_PAGES }o--o{ MONITORS : shows
```

| Table | Key columns |
|---|---|
| `organizations` | id, name, slug (unique), plan_id, created_at |
| `organization_members` | organization_id, user_id, role (Owner/Admin/Member/Viewer), PK (organization_id, user_id) |
| `plans` | id, name, max_monitors, min_interval_seconds, raw_retention_days, max_channels, max_api_keys, max_status_pages, api_requests_per_minute, request_runs_per_minute, request_runs_per_day, request_history_size (docs/plans.md) |
| `monitors` | id, organization_id, name, url, method, headers (jsonb, secret values encrypted), body, expected_status (codes and ranges, see 6.10), max_response_ms, body_contains, interval_seconds, timeout_seconds, failure_threshold (default 3), recovery_threshold (default 2), is_paused, state (Unknown/Up/Down), consecutive_failures, consecutive_successes, last_checked_at, **next_run_at, lease_owner, lease_until** |
| `check_results` | id (bigint), monitor_id, organization_id, checked_at, success, status_code, response_ms, error_type, error_message, worker_id |
| `check_rollups` (one table with hourly and daily rows) | monitor_id, organization_id, granularity (Hour/Day), bucket_start, total, counted, successes, failures, errors (jsonb by error type), latency_count, latency_sum_ms, latency_min_ms, latency_max_ms, histogram (integer[], ADR 0014), updated_at; PK (monitor_id, granularity, bucket_start) |
| `worker_jobs` | name, lease_owner, lease_until, watermark: jobs that one worker runs at a time (rollups, retention) |
| `incidents` | id, monitor_id, organization_id, started_at, resolved_at, status (Open/Resolved), cause, failed_checks |
| `alert_channels` | id, organization_id, type (Email/Webhook), name, target (email address, or scheme and host of a webhook), target_ciphertext (webhook URL, encrypted), signing_secret (encrypted), is_enabled, scope (AllMonitors/Selected), test_requested_at |
| `monitor_alert_channels` | monitor_id, channel_id |
| `alert_deliveries` (outbox) | id, organization_id, incident_id, channel_id, monitor_id, recipient_user_id, event (Opened/Resolved/Test/ConfigurationError/ConfigurationFixed), payload (jsonb), status (Pending/Sent/Failed/Dead), attempts, next_attempt_at, last_error (a code), lease_owner, lease_until, created_at, sent_at |
| `api_keys` | id, organization_id, name, key_prefix, key_hash (SHA-256), scopes, created_by, created_at, last_used_at, revoked_at |
| `status_pages` / `status_page_monitors` | id, organization_id, slug (unique across organizations), title, description, no_index, is_published, published_at, version, created_at, updated_at; status_page_id, monitor_id, organization_id, display_name, position (PK status_page_id, monitor_id) |
| `audit_log` | organization_id, user_id, action, entity, entity_id, details, created_at (no foreign keys, like FinCore) |
| `request_runs` | id, organization_id, user_id, method, url (secret query values replaced), headers (jsonb, secret values not stored), body_type, body, body_omitted, status_code, error_code, duration_ms, ran_at (ADR 0023) |
| `refresh_tokens` | user_id, family_id, previous_id, token_hash (SHA-256), created_at, expires_at, used_at, replaced_by, revoked_at, ip, user_agent |
| `one_time_tokens` | user_id, purpose (ConfirmEmail/ResetPassword), token_hash, created_at, expires_at |
| `organization_invitations` | organization_id, email, role, token_hash, invited_by, expires_at, accepted_at, revoked_at |

Important indexes: `monitors (next_run_at) WHERE NOT is_paused`, `check_results (monitor_id, checked_at DESC)`, unique `status_pages (slug)`, unique `api_keys (key_prefix)`, `alert_deliveries (next_attempt_at) WHERE status = 'Pending'`.

## 6. Key mechanisms

### 6.1 Scheduling with leases
Every worker polls and claims a small batch atomically, so two workers never claim the same monitor:

```sql
WITH due AS (
  SELECT id FROM monitors
  WHERE NOT is_paused AND next_run_at <= now()
    AND (lease_until IS NULL OR lease_until < now())
  ORDER BY next_run_at
  LIMIT @batch
  FOR UPDATE SKIP LOCKED
)
UPDATE monitors m
SET lease_owner = @worker, lease_until = now() + make_interval(secs => m.timeout_seconds + 30)
FROM due WHERE m.id = due.id
RETURNING m.*;
```

After the check, in **one transaction**: insert the result, update counters and state, open or resolve the incident, insert outbox rows, set
`next_run_at = checked_at + interval (+ small jitter)`, clear the lease. If a worker dies mid-check, the lease expires and another worker picks the monitor up.
Checks run concurrently with a bounded degree of parallelism and a global timeout.

Phase 3 notes (details: ADR 0003): the time is a parameter and not `now()`. `monitors` has `settings_version` (raised by every change of
target, schedule, expectations or headers) and `last_status_code`, `last_response_ms`, `last_error_type`. A result counts only while the lease
is held and the version is unchanged. Incidents and outbox rows follow in phase 4; until then a check returns a `StateTransition`.

Results and check-now: `results` are paged, the newest first, `from` included and `to` not. `stats` knows `1h` and `24h` and is calculated from
raw rows; `InternalError` and `ConfigurationError` are not counted. `check-now` makes a monitor due, once in 10 s. An `InternalError` (a fault of Pingra) or
`ConfigurationError` (a stored secret cannot be read) is recorded and changes neither state nor counters, and neither does a result that arrives while the monitor is paused. The Worker waits until the
migrations are applied.

### 6.2 Check execution
`HttpClient` per check with: connect and total timeouts, no automatic redirects (followed manually, max 5, each hop re-validated),
response body read only up to a limit (for example 64 KB, enough for `body_contains`), `User-Agent: Pingra/1.0`.
A check is successful when the status matches, the response time is within the limit, and the optional text is found.
Error types: `Timeout`, `Dns`, `Connect`, `Tls`, `UnexpectedStatus`, `TooSlow`, `BodyMismatch`, `Blocked` (SSRF guard), `TooManyRedirects`,
`ConfigurationError` (a stored secret cannot be read), `InternalError` (a fault of Pingra). Details: ADR 0012 and `docs/ssrf.md`. HEAD cannot be combined with `body_contains`.

### 6.3 Incident state machine
- `Up` and `failure_threshold` consecutive failures: set state `Down`, open an incident, enqueue `Opened` alerts.
- `Down` and `recovery_threshold` consecutive successes: set state `Up`, resolve the incident, enqueue `Resolved` alerts.
- One open incident per monitor (partial unique index on `incidents (monitor_id) WHERE status = 'Open'`).
- Pausing a monitor or deleting it closes its open incident.

### 6.4 Alerts (outbox)
The dispatcher claims pending rows with `SKIP LOCKED`, sends them, and updates the status. Retries use a fixed, growing
schedule (30 s, 2 min, 10 min, 1 h, 6 h); after six attempts the row becomes `Dead` and is visible in the UI. Delivery is at least once. Details: ADR 0013,
for receivers: `docs/webhooks.md`.
Webhooks are signed: `X-Pingra-Signature: t=<unix>,v1=<HMAC-SHA256(secret, t + "." + body)>`, with a delivery id for receiver-side idempotency.
Email goes through SMTP (in development a catch-all such as Mailpit in Docker Compose).

### 6.5 Analytics and retention
Raw results are kept per plan (7 or 30 days). The Worker rolls them up into one table with hourly and daily rows, `check_rollups`: one row per monitor and hour and
one per monitor and day, told apart by `granularity` (ADR 0014), and deletes expired rows in batches (docs/retention.md, ADR 0015). Expected volume: 1,000 monitors at 1 check per
minute is about 1.4 million rows per day, so queries must use the indexes and rollups (docs/scale-check.md).

**Uptime**, everywhere in Pingra (raw statistics, rollups, charts, status page):

- Uptime = successful checks ÷ counted checks, in percent with two decimals. It is never rounded up to 100 while a check failed.
- **Counted** are all results of the target: successes and every failure of the target (`Timeout`, `Dns`, `Connect`, `Tls`,
  `UnexpectedStatus`, `TooSlow`, `BodyMismatch`, `Blocked`, `TooManyRedirects`).
- **Not counted** are faults of Pingra (`InternalError`, and `ConfigurationError` when a stored secret cannot be read). They are stored and
  shown, and the rollups count them under errors, but they say nothing about the target.
- **Paused** periods have no results, so they neither raise nor lower the uptime. A result that arrives while a monitor is paused is not
  recorded (phase 3).
- A period without counted checks has **no** uptime (null, shown as "no data"), not 100 %.
- **Maintenance windows** do not exist yet. When they come, results inside them will be stored and not counted, like faults of Pingra.
- Uptime is a share of checks, not of time: a monitor checked every minute and one checked every hour weigh each check the same.
- Days and hours are cut in UTC.

Latency figures (average, minimum, maximum, p50, p95, p99) use counted results with a response time. From rollups the percentiles are
estimated from a histogram with at most 7.5 % error (ADR 0014); from raw results they are exact (nearest rank).

**Charts** (`GET /organizations/{id}/monitors/{id}/chart`, `GET /organizations/{id}/chart-summary`):

- A named range ending now (`24h` default, `7d`, `30d`, `90d`) or `from` and `to` (at most 299 days; `to` is clamped to now). Wrong
  input is 400 with `invalid_value`, `required` or `out_of_range` on `range`, `from` or `to`.
- The resolution follows from length and age: **Raw** for at most 2 days that start no more than 6 days ago (buckets of 1, 5, 15, 30
  or 60 minutes, the smallest that fits), **Hour** for at most 12 days that start no more than 89 days ago, **Day** otherwise. The
  margins of one day keep a chart away from data that retention may just have deleted.
- **Never more than 300 points.** Every bucket of the period is returned, also without data: such a bucket has zero checks and null
  figures, and the web client draws a gap, never a zero. The first bucket is whole and can start before `from`.
- The response says which resolution and bucket length it used, has a summary (uptime, average, p50, p95, p99) and the incidents that
  overlap the period (at most 100, `incidentsTruncated` when there are more).
- The summary of the organization (Overview) always reads hourly or daily rollups, never raw results, and lists the uptime of each
  monitor. Data of the last hour appears there after the next rollup run.

### 6.6 Multi-tenancy and isolation
- The tenant is resolved from the route (`/api/v1/organizations/{orgId}/...`) and checked against membership (or the API key's organization).
- EF Core global query filters on every tenant entity.
- **PostgreSQL row-level security** as a second line: the connection sets `app.current_org` and policies compare it with `organization_id`.
- Automated tests try to read and write across tenants and must fail.

### 6.7 SSRF defense (outbound requests to user-supplied URLs)
- Only `http` and `https`, optional port allow-list.
- Resolve DNS and reject loopback, private (RFC 1918), link-local, multicast, unique-local IPv6 and cloud metadata addresses.
- Validate the **resolved IP at connect time** (`SocketsHttpHandler.ConnectCallback`) to defeat DNS rebinding, and re-validate every redirect hop.
- Timeouts, response size limit, no credentials in URLs, no custom `Host` header override.
- A configuration allow-list lets the demo environment reach `demo-target` only; the default is "block everything private".
- Unit tests cover IPv4, IPv6, mapped addresses, decimal/hex/octal IP encodings and redirects to internal hosts.

### 6.8 API keys and rate limiting
- Key format `pgr_<prefix>_<secret>`; only a SHA-256 hash is stored; the full key is shown once. Scopes: `monitors:read`, `monitors:write`, `results:read`.
- Two authentication schemes: JWT for the web client, API key for programmatic access.
- Rate limits per API key and per IP (fixed or sliding window in Redis, so they hold across API instances), with `429`, `Retry-After` and
  `X-RateLimit-*` headers. Plan limits (monitors, minimum interval) are enforced in the application layer and tested.

### 6.9 Secrets
Header values marked secret (for example `Authorization` of the monitored API) are encrypted at rest and never returned by the API (masked).
Signing secrets and SMTP credentials come from configuration and are never logged.
Details: ADR 0010 (AES-256-GCM, versioned keys).

### 6.10 Monitors (phase 2 notes)
- **URL**: absolute `http` or `https`, host required, no user info, at most 2048 characters, stored normalized without fragment.
  This checks syntax only. The SSRF guard of 6.7 works at execution time (phase 3) and is authoritative.
- **Expected status**: up to 10 comma separated codes (100 to 599) or ranges; spaces and tabs are tolerated; stored sorted, without
  spaces and duplicates; ranges are not merged. Default `200-299`. Test vectors: `tests/shared/expected-status.json`.
- **Headers**: RFC 9110 token names (at most 100 characters), unique regardless of case, at most 20; values are printable ASCII and
  tab, at most 1024 characters. `Host`, `Content-Length`, `Transfer-Encoding`, `Connection`, `Upgrade`, `Keep-Alive`, `TE`, `Trailer`,
  `Proxy-*` and `Sec-*` are forbidden.
- **Secret headers**: responses contain `value: null`. On update, a missing or empty value keeps the stored one of the same name.
  Making a secret header plain requires the value. A new origin (scheme, host, port) keeps no stored value: each secret has to be
  sent again or left out of the list, which deletes it (ADR 0010).
- **PATCH**: a missing property stays unchanged, null clears an optional one. Changing the method away from POST drops a stored body;
  a body that is sent with another method is an error.
- **Plan**: paused monitors count. Count and insert run under the row lock of the organization. The interval minimum is checked when the
  interval changes, so a monitor can still be edited after a downgrade.
- **List**: carries a `summary` with the counts of all monitors (regardless of filters) and the limit of the plan.
- Pause and resume are idempotent. Resume sets `next_run_at` to now. State and lease columns exist and are unused until phase 3.

### 6.11 Public status pages (phase 5 notes)
- Opt-in per organization, up to the plan limit (`max_status_pages`). Owners and Admins manage them (docs/role-matrix.md).
- Slug: 3 to 50 lower-case letters, digits and single hyphens, unique across organizations; reserved names such as `api`, `admin`,
  `status`, `login` are refused. Title up to 100, description up to 500 characters, up to 50 monitors, public name up to 60.
- Each chosen monitor has a separate public name. The public answer never contains URLs, headers, secrets, causes, notes, channel
  information or ids (ADR 0017).
- State per monitor: **operational**; **degraded** when its open incident is "too slow"; **down** for any other open incident;
  **unknown** when it is paused or was never checked (an addition to the three states of the first draft). The banner shows the worst
  state; unknown only when every monitor is unknown.
- 90 daily bars from daily rollups (today last, `null` uptime for days without checks) and the incidents of the last 90 days, newest
  first, at most 50.
- Unknown and unpublished slugs give the same `404 status_page_not_found`, so slugs cannot be enumerated.
- Cache, ETag, rate limit and headers: ADR 0016. A visitor sees a new incident at most about 60 seconds late; a change of the page
  and unpublishing at once.
- Web: `/status/:slug` outside the application shell. It restores no session and sends no token, so it never calls the refresh
  endpoint. Light and dark follow the theme; a page can ask search engines not to index it.

### 6.12 Request runner (request-runner phase notes)
- Members and above send one request (GET, POST, PUT, PATCH, DELETE, HEAD, OPTIONS) from the API and see status, headers, timings,
  redirects and a text body. API keys are never accepted. Details: docs/request-runner.md, ADR 0023.
- The same outbound client and SSRF guard as the check engine, with the same allow-list for private hosts; every redirect hop is
  checked again (docs/ssrf.md).
- Bounded: 20 s, 256 KB request body, 1 MB response body after decompression (then `truncated`), header count and size, URL length,
  5 redirects. Binary answers are described, not returned. Answers are text, never HTML.
- Rate limits per member (configuration) and per organization (plan), on the Redis limiter. Audit per run with method, host,
  outcome and time only. Metric `pingra.request_runner.runs` by outcome.
- A history of the newest runs (plan limit) without secret values. A run or a request can become a monitor under the monitor
  rules (GET, HEAD and POST only); what cannot be converted is listed.

## 7. API surface (v1)

- `POST /auth/register`, `/auth/login`, `/auth/refresh`, `/auth/logout`, email confirmation and password reset
- `GET/POST /organizations`, `GET/PATCH /organizations/{id}`, `GET/POST/DELETE /organizations/{id}/members`, invitations
- `GET/POST /organizations/{id}/monitors`, `GET/PATCH/DELETE .../monitors/{monitorId}`, `POST .../pause`, `POST .../resume`, `POST .../check-now`
- `GET .../monitors/{monitorId}/results?from&to&page`, `GET .../monitors/{monitorId}/stats?range=24h|7d|30d`
- `GET .../incidents`, `GET .../incidents/{id}`
- `GET .../incidents` (status, monitorId, page), `GET .../incidents/{id}` with its messages
- `GET/POST .../channels`, `GET/PATCH/DELETE .../channels/{id}`, `POST .../channels/{id}/test` (once in 10 s), `POST .../channels/{id}/rotate-secret`
- `GET/PUT .../monitors/{id}/channels`
- `GET/POST/DELETE .../api-keys`
- `GET/POST .../status-pages`, `GET/PUT/DELETE .../status-pages/{id}`, `POST .../status-pages/{id}/publish`, `POST .../status-pages/{id}/unpublish`
- Public, unauthenticated and cached: `GET /public/status/{slug}` (section 6.11)
- Platform admin (policy `PlatformAdmin`: the flag is read from the database on every request; never with an API key):
  `GET /admin/organizations` (paged), `GET /admin/plans`, `PATCH /admin/organizations/{id}/plan` with `{ "plan": "<name or id>" }`,
  audited. A downgrade deletes nothing and refuses new creations above the limits (docs/plans.md)
- Health: `/health/live`, `/health/ready`

Errors use RFC 7807 problem details with a stable `code` field, so clients never depend on message text (a lesson from FinCore).

## 8. Web client screens

Sign in and register, organization switcher, dashboard (monitor list with state, uptime, last response time), monitor detail
(graphs, recent checks, incidents), monitor create and edit, incidents list, alert channels, API keys, status pages with an editor,
team members, plan and usage, platform admin screens, public status page (separate layout without the shell, light and dark).
Angular with standalone components and signals, lazy-loaded routes, Chart.js for graphs.

## 9. Testing strategy

- **Domain unit tests**: incident state machine, threshold logic, plan limits, SSRF address classification, signature creation.
- **Application tests** with in-memory fakes.
- **Integration tests on real PostgreSQL** (Testcontainers): migrations, query filters and RLS, lease claiming, outbox claiming.
- **Concurrency tests**: several workers and many monitors: every monitor is checked exactly once per interval; a crashed worker's monitors are recovered after lease expiry;
  two dispatchers never send the same alert twice.
- **API tests** with `WebApplicationFactory`: authorization, tenant isolation, rate limiting, API keys.
- **Web**: component and service tests with Vitest in headless Chromium (Playwright provider); Playwright end-to-end later.
- **Runner**: xUnit v3 on Microsoft Testing Platform (selected in `global.json`; run one project with `dotnet test --project <path>`).
- **Test project layout**: `Domain.Tests` and `Application.Tests` hold pure unit tests; `Integration.Tests` holds everything that needs
  a database or a host, in one folder per area (Persistence, Api, Auth, Organizations, Worker, DemoTarget, Security, Architecture).
- Mutation checks on critical logic (break it on purpose, the test must fail), as in FinCore.

## 10. Phases and acceptance criteria

| Phase | Content | Done when |
|---|---|---|
| **0 Skeleton** | Monorepo, solution, Docker Compose (PostgreSQL, Redis), API and Worker hosts, Angular shell, migrations, CI | `docker compose up -d` (infrastructure) and `--profile app` (everything) work; CI is green; one Testcontainers test applies migrations |
| **1 Accounts and organizations** | Identity, JWT plus cookie refresh, organizations, members, roles, tenant resolution, query filters | A user creates an org, invites a member; cross-tenant access tests fail as required |
| **2 Monitors** | Monitor CRUD, plans and limits, secrets, validation, UI list and form | Limits enforced (monitors and minimum interval); secrets never returned |
| **3 Check engine** | Lease claiming, runner, SSRF guard, results, DemoTarget, results UI | **Demoable**: monitors check themselves; two workers never double-check |
| **4 Incidents and alerts** | State machine, incidents, outbox, email and signed webhook, retries, channels UI | Breaking DemoTarget opens an incident and sends one alert; recovery resolves it |
| **5 Analytics and status page** | Rollups, retention, stats endpoints, graphs, public status page with cache | Uptime and p95 correct; old data cleaned; status page public |
| **6 API keys and rate limits** | Keys, scopes, Redis rate limiter, usage page | 429 behaviour correct across two API instances |
| **7 Hardening** | RLS, observability (Serilog, OpenTelemetry, metrics), load test, security review, ADRs, C4, README | Documented, measured, reviewed |
| **Request runner** | One request from the server with the SSRF guard, limits, history without secrets, convert to monitor; web page | Every refusal has its specific code; no secret in history, audit or logs; API keys refused |
| **8 Stretch** | SignalR live dashboard, partitioning, Playwright, simulated billing | Optional |

Every phase ends with working, tested software and a short report. After phase 3 there is already a demo.

## 11. Demo mode (no hosting needed)

- `docker compose up -d` starts the infrastructure only (PostgreSQL, Redis, Mailpit).
- `docker compose --profile app up -d --build` starts everything, including **Pingra.DemoTarget** (endpoints such as `/ok`, `/slow?ms=`, `/flaky?rate=`, `/status/{code}`, and a switch that makes `/health` fail on demand).
- A **seeder** creates a demo organization, monitors, 30 days of synthetic history, a few incidents and a status page, so graphs are populated immediately.
- Demo script: start, show the dashboard, flip DemoTarget to failing, watch an incident open and the alert arrive in Mailpit, flip it back, watch it resolve.
- Deliverables for the portfolio: README with GIF/video, screenshots, C4 diagrams, ADRs, CI badge. Hosting, if any, is decided later (and must be checked against current free tiers).

## 12. Repository layout and conventions

```
pingra/
  src/
    Pingra.Domain/  Pingra.Application/  Pingra.Infrastructure/
    Pingra.Api/  Pingra.Worker/  Pingra.DemoTarget/
  tests/
    Pingra.Domain.Tests/  Pingra.Application.Tests/  Pingra.Integration.Tests/   see section 9 for what goes where
  web/                     Angular application
  docs/                    spec, ADRs, C4 diagrams
  docker/                  Dockerfiles, nginx config
  scripts/                 secret check, git hook installer
  docker-compose.yml
  .github/workflows/
  Pingra.sln  Directory.Build.props  Directory.Packages.props  global.json
  README.md  CLAUDE.md (local, git-ignored)
```

Conventions: .NET 10, nullable enabled, central package management, EF Core with Npgsql, local `dotnet-ef` tool manifest,
small commits with clear messages, a blocking secret check in a pre-commit hook, `.env.example` committed and `.env` ignored,
line endings normalized with `.gitattributes`, no real secrets anywhere in the repository.

## 13. Open questions and risks

- Email in development: Mailpit in Compose. Real sending later needs an SMTP provider (outbound SMTP ports are often blocked on cloud hosts; see FinCore).
- Volume: rollups and retention must exist before load tests, or tables grow quickly.
- Scope creep: payments, multi-region and a visual request builder are explicitly out of scope until the MVP is done. The
  request runner (6.12) is a deliberate, bounded exception: one request, no collections, no scripts.
- Time: unknown. Phases are independent and each leaves a working product; stop at any phase boundary.
