# Observability

Health, metrics, traces and logs of the API and the Worker (phase 6, part C).

## Ports

| Port | API | Worker |
| --- | --- | --- |
| 8080 | The public API, `/health/live`, `/health/ready` | none |
| 8081 (`Management:Port`) | `/health/details`, `/metrics` | `/health/live`, `/health/ready`, `/health/details`, `/metrics` |

The management port is for operators and Prometheus. Do not publish it to the internet. Compose keeps it inside its own network.

- **API:** the management port is off unless `Management:Port` is set. Kestrel must listen on that port too, for example with
  `ASPNETCORE_HTTP_PORTS="8080;8081"` and `Management__Port=8081`, as in `docker-compose.yml`.
- **Worker:** it now runs a small web host whose only job is the management port. Kestrel listens there and nowhere else
  (`Management:Port`: 8081 by default, 5081 in Development).

Requests that arrive on the management port are handled by a separate pipeline before any other middleware. That pipeline
uses plain middleware, not routing, so its paths never become routes of the public API. Any other path on that port returns
404, so the public API is not reachable there.

## Health

| Endpoint | Says | Status codes |
| --- | --- | --- |
| `/health/live` | `{"status":"Healthy"}` while the process runs. Checks nothing. | 200 |
| `/health/ready` | The overall status only, without the names or descriptions of the checks. | 200 Healthy or Degraded, 503 Unhealthy |
| `/health/details` (management port) | Every check: name, status, a fixed description, duration and numbers. Never an exception text or connection string. | 200 or 503 |

| Check | Host | Unhealthy when | Status when failing |
| --- | --- | --- | --- |
| `postgres` | both | PostgreSQL cannot answer `SELECT 1` within 3 s | Unhealthy |
| `redis` | both | Redis cannot answer a ping within 3 s | Unhealthy |
| `worker` | API | No worker heartbeat younger than `Health:WorkerHeartbeatMaxAge` (90 s) | Degraded: the API still works, but nothing is checked |
| `heartbeat` | Worker | The worker's own heartbeat has not reached the database within the same 90 s | Unhealthy |

Each Worker process writes a row to `worker_heartbeats` every 15 s (`Worker:Heartbeat:Interval`). Rows of processes that have
been gone for a day are removed.

The heartbeat shows that the process runs and can write to the database. It does not prove that every loop is making progress.
For that, watch the start delay of checks and the age of the oldest waiting delivery, below.

## Metrics

Prometheus scrapes `/metrics` on the management port. The OpenTelemetry Prometheus exporter (`1.21.0-beta.1`) is only published
as a beta. Names are as Prometheus shows them.

| Metric | Type | Tags | What it shows |
| --- | --- | --- | --- |
| `pingra_checks_completed_total` | counter | `outcome` (`up` or the error type, e.g. `timeout`) | Checks per second |
| `pingra_checks_duration_seconds` | histogram | `outcome` | How long checks take |
| `pingra_checks_start_delay_seconds` | histogram | none | How long after its due time a check started: lease claim lag plus queueing. Grows when the workers cannot keep up |
| `pingra_alerts_deliveries_total` | counter | `result` (`sent`, `will_retry`, `dead`, `gone`, `lease_lost`), `reason` | Deliveries by state and failure reason |
| `pingra_outbox_depth` | gauge | none | Deliveries waiting to be sent or retried |
| `pingra_outbox_oldest_age_seconds` | gauge | none | Age of the oldest waiting delivery |
| `pingra_rollups_lag_seconds` | gauge | none | Now minus the rollup watermark |
| `pingra_retention_deleted_rows_total` | counter | `kind` (`RawResults`, `HourlyRollups`, ...) | Rows deleted per table. A dry run counts nothing |
| `pingra_rate_limit_rejections_total` | counter | `policy` | Requests answered with 429 |
| `pingra_rate_limit_store_fallbacks_total` | counter | none | Rate-limit decisions made in process because Redis was down |
| `pingra_api_keys_authentications_total` | counter | `outcome` (`success`, `invalid`, `not_accepted`) | Requests that presented an API key. Never the key or its prefix |
| `pingra_request_runner_runs_total` | counter | `outcome` (`response`, an error code such as `blocked_address` or `timeout`, `invalid`, `rate_limited`) | Runs of the request runner (docs/request-runner.md). Never the host, URL or a header |
| `pingra_status_pages_signal_failures_total` | counter | `reason` | Status page version bumps skipped because Redis failed |
| `http_server_request_duration_seconds` | histogram | method, route, status | ASP.NET Core |
| Npgsql metrics (`db_client_*`) | various | pool | Connection pool use |

How the three gauges are collected:
- Every worker reads them from the database every 15 s (`Worker:Gauges:Interval`), so a scrape never waits for a query.
- The ages are computed at scrape time, so they keep growing between two readings.
- The values are global, not per worker. With several workers, use `max()`.

Tag values come from closed sets. The delivery `reason` is the stored failure code, e.g. `status_503` or `timeout`.

## Traces and OTLP

- Set `Telemetry:OtlpEndpoint` (environment variable `Telemetry__OtlpEndpoint`), e.g. `http://otel-collector:4317`, to turn
  on tracing and to export both metrics and traces over OTLP.
- Without it, no tracer exists and nothing leaves the process except what Prometheus scrapes.
- What is traced:
  - incoming API requests (not `/health`), with the query string removed;
  - database commands (Npgsql; the SQL text with parameters, never their values);
  - one span per check (`check`, tag `pingra.monitor_id`) and per delivery (`delivery`, tag `pingra.delivery_id`).
- Outgoing HTTP is never traced. Those requests go to the targets and webhooks of tenants.

## Logs

- Both hosts write to the console.
- **In Development:** a readable line per event.
- **Everywhere else:** one JSON object per line (Serilog `JsonFormatter`), with `Timestamp`, `Level`, `MessageTemplate`,
  `RenderedMessage`, `Exception` and every property as a field.
  - API: `CorrelationId` (from `X-Correlation-Id`) and `Application`.
  - Worker: `WorkerId`.
- Secrets are removed before anything is written:
  - `SecretScrubber` cleans properties: API keys keep only their prefix, JWTs are removed.
  - The formatter cleans exception texts the same way (`LogFormat`, `LogFormatTests`).
- Levels are set under `Serilog:MinimumLevel` in `appsettings.json`. The sinks are set in code, not in settings.

## The observability profile

```bash
docker compose --profile app --profile observability up -d --build
# Grafana: http://localhost:3000 (admin / GRAFANA_ADMIN_PASSWORD, default grafana_dev_change_me)
# Prometheus: http://localhost:9090/targets
docker compose --profile app --profile observability down
```

| File | What it is |
| --- | --- |
| `deploy/observability/prometheus.yml` | Scrapes `api:8081` and `worker:8081` every 15 s |
| `deploy/observability/grafana/provisioning/` | The Prometheus data source and the dashboard provider |
| `deploy/observability/grafana/dashboards/pingra.json` | One dashboard with a panel for every metric above |

Prometheus keeps 2 days of data and neither service keeps a volume: this is a demo, not a monitoring setup.

`ObservabilityConfigTests` keeps the files in step with the code:
- every metric that a panel queries exists in the code;
- every Pingra metric has a panel;
- Prometheus scrapes the ports that the hosts open.

`promtool check config` accepts `prometheus.yml`. The profile itself has not been started, and the dashboard queries have not
been run against real data.
