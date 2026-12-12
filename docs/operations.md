# Operations

Configuration, secrets, database migrations and roles. Health, metrics, traces and logs: [observability.md](observability.md).

## Configuration and secrets

- Options classes bind the `Database`, `Redis`, `Jwt`, `Auth`, `Email`, `Web`, `Checks`, `Alerts`, `Worker`, `PublicStatus`,
  `RateLimiting`, `ReverseProxy`, `Management` and `Health` sections and are validated at startup. `Telemetry:OtlpEndpoint`
  switches on traces and the OTLP export ([observability.md](observability.md)).
- Environment variables override files (for example `Database__ConnectionString`).
- `.env.example` is committed, `.env` is ignored. No real secrets are stored in the repository; local
  defaults are obvious placeholders containing `change_me`.
- **Placeholders are for local use only.** Outside the Development environment the API and the Worker refuse to
  start while any value in the `Database`, `Redis`, `Jwt`, `Email`, `Secrets` or `ConnectionStrings` sections contains a
  placeholder (`change_me`, `change-me`, `changeme`). `Jwt:SigningKey` must be at least 32 bytes everywhere.
- **Encryption of stored secrets** ([ADR 0010](adr/0010-secret-encryption.md)): API and Worker both need
  `Secrets__Encryption__ActiveKeyId` and `Secrets__Encryption__Keys__<id>` (base64 of 32 random bytes, for example from
  `openssl rand -base64 32`). Compose passes `k1` and `k2` on (see `.env.example`). Losing the key loses the stored secrets.
  Development has a committed placeholder key.
- **Alerts**: the Worker needs the same `Email` settings as the API, and `Web:BaseUrl` for the links. `Alerts:PollInterval` (1 s),
  `Alerts:MaxConcurrency` (10 per process), `Alerts:SendTimeout` (20 s), `Alerts:LeaseMargin` (30 s), `Alerts:WebhookTimeout` (10 s),
  `Alerts:ShutdownGracePeriod` (20 s), `Alerts:RetryDelays` (30 s, 2 min, 10 min, 1 h, 6 h; there is one attempt more than delays).
  Delivery is at least once ([ADR 0013](adr/0013-outbox-delivery-and-webhook-signing.md)).
- **Redis**: API and Worker both need `Redis:ConnectionString`; `Redis:KeyPrefix` (`pingra:`) separates deployments that share one
  Redis. The Worker uses Redis only to tell status pages that an incident opened or closed. In Redis there is nothing that
  cannot be lost: the cache and rate limits fall back when it is down (ADR 0016, ADR 0019).
- **Rate limits** ([ADR 0019](adr/0019-rate-limiting-with-gcra-on-redis.md)): `RateLimiting:AuthPerMinute` (20 per address for
  sign-in, registration, token and invitation endpoints, and for failed API keys), `RateLimiting:PublicStatusPerMinute` (120 per
  address), `RateLimiting:ApiKeyPerMinute` (120 per key); all keys of an organization also share the plan limit (Free 60, Pro 600
  per minute). Every other signed-in request: `RateLimiting:UserPerMinute` (600 per user). `RateLimiting:KeyPrefix` (`pingra:rl:`).
- **Web client in production** ([ADR 0021](adr/0021-web-security-headers-and-same-origin.md)): `docker/web.Dockerfile` serves the
  built client with nginx and a strict Content Security Policy, and passes `/api/` to the API (`PINGRA_API_UPSTREAM`), so there is one
  origin and no CORS. Behind TLS, add HSTS at the edge. Check the headers: `cd web && WEB_URL=http://127.0.0.1:8088 node e2e/headers.mjs`.
- **Reverse proxy** (off by default): `ReverseProxy:Enabled`, `ReverseProxy:TrustedProxies`, `ReverseProxy:TrustedNetworks` (CIDR, never
  `/0`), `ReverseProxy:Hops` (1). Only `X-Forwarded-For` from those proxies is believed ([ADR 0019](adr/0019-rate-limiting-with-gcra-on-redis.md)).
- **Rollups and retention**: the Worker rolls up results every minute (`Worker:Rollups:Interval`) and deletes old rows every hour
  (`Worker:Retention:Interval`). Ages, batch sizes and a dry run: [docs/retention.md](retention.md).
- **Check runner**: `Checks:PollInterval` (1 s), `Checks:MaxConcurrency` (10 per process), `Checks:ShutdownGracePeriod` (20 s),
  `Checks:AddressConnectTimeout` (5 s). Any number of workers can run; their clocks must differ by less than 10 s
  ([ADR 0003](adr/0003-scheduling-with-database-leases.md)).
- **Private hosts.** Checks connect to public addresses only, and not to ports of mail, database and similar
  services (`Checks:BlockedPorts`). `Checks:AllowedPrivateHosts` names the exceptions for the demo
  (Development: `localhost` and `demo-target`). Outside Development API and Worker refuse to start with anything but `demo-target`.
  What the guard does and does not protect: [docs/ssrf.md](ssrf.md).
- **Stored secret headers belong to an origin.** When the scheme, host or port of a monitor's URL changes, every secret
  header needs its value again, otherwise the API answers 400 with `secret_header_value_required` (also when `headers` is
  not sent). A `headers` list without the secret deletes it, which is allowed. Changing only the path or the query keeps
  stored secrets.
- `scripts/check-secrets.sh` blocks commits containing passwords, connection-string passwords, JWTs, API keys,
  private keys or a tracked `.env` file (pre-commit hook locally, `--all` and `--history` in CI).

## Pinned pre-release package

`OpenTelemetry.Exporter.Prometheus.AspNetCore` (the `/metrics` endpoint on the management port) is only published as a beta.
It is pinned to exactly `[1.21.0-beta.1]` in `Directory.Packages.props`, so a restore never moves to another pre-release on
its own. Update it deliberately: read the release notes, change the pin, and run the Observability tests
(`-namespace Pingra.Integration.Tests.Observability`), which scrape the endpoint. Move to a stable version once one is
published ([ADR 0022](adr/0022-observability-and-the-management-port.md)).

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
query inside its tenant ([ADR 0020](adr/0020-row-level-security.md)). Migrations run as the owner of the tables:

- `Database:ConnectionString`: the application login (Compose: `PINGRA_APP_DB_USER` / `PINGRA_APP_DB_PASSWORD`).
- `Database:MigrationConnectionString`: the owner (Compose: `POSTGRES_USER`). Empty: migrations use `ConnectionString`.

Compose creates the login when the PostgreSQL volume is new (`deploy/postgres/10-app-role.sh`). For a volume that already
exists, create it once (the migration creates `pingra_app` and its privileges):

```bash
docker compose exec postgres psql -U pingra -d pingra -c "CREATE ROLE pingra_app NOLOGIN" # skip if it exists
docker compose exec postgres psql -U pingra -d pingra \
  -c "CREATE ROLE pingra_app_user LOGIN IN ROLE pingra_app PASSWORD '<the value of PINGRA_APP_DB_PASSWORD>'"
```

`dotnet run` with `appsettings.Development.json` still connects as the owner: it works, without the protection of the
policies.


## Platform admins

A platform admin lists all organizations and assigns plans (docs/plans.md, docs/role-matrix.md). The flag is the column
`users.is_platform_admin`. **There is no endpoint, screen or setting that grants it**, also not for platform admins, so nobody can
promote themselves through the application. It is granted and taken back by whoever operates the database, with the owner of the
tables (the migration login), never with the application login:

```bash
# Grant (the address as the user registered it; matching ignores case)
docker compose exec postgres psql -U pingra -d pingra \
  -c "UPDATE users SET is_platform_admin = true WHERE normalized_email = upper('admin@example.com') RETURNING id, email"

# Take back
docker compose exec postgres psql -U pingra -d pingra \
  -c "UPDATE users SET is_platform_admin = false WHERE normalized_email = upper('admin@example.com') RETURNING id, email"

# Who has it
docker compose exec postgres psql -U pingra -d pingra -c "SELECT id, email FROM users WHERE is_platform_admin"
```

- The admin endpoints read the flag on every request, so both take effect at the next request.
- The web app shows the admin screen (`/admin`, linked in the user menu) from the `platform_admin` claim of the access token. After
  a grant, the link appears with the next token: at the latest after 15 minutes, at once after signing in again. After taking it
  back, the link may stay visible for up to 15 minutes, but every request behind it is refused with 403.
- The same command works for a local database (`dotnet run`): connect with the owner from `appsettings.Development.json`.
- Deliberately no configuration option for this: a setting that promotes an address at startup would keep granting the flag on
  every start, to whoever registers that address, and would be one more secret-like value in the configuration.
- The account needs a confirmed email address to sign in at all; grant the flag to an existing, confirmed account.
