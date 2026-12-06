# ADR 0022: Observability behind a management port

- Status: Accepted
- Date: 2026-12-07

## Context

Before phase 6, part C:
- `/health/ready` told any visitor the names and outcomes of its checks.
- The Worker had no HTTP endpoint at all, so nothing outside the process could tell whether it was alive.
- A few counters existed (rate limits, status page signals), but nothing exported them.
- Logs were plain text lines.

The specification asks for health with a Worker heartbeat, OpenTelemetry metrics and traces, a Prometheus endpoint "on a
separate internal port or protected path", and JSON logs.

## Decision

**A management port (`Management:Port`), in both hosts.**
- Requests that arrive on it get their own pipeline, before every other middleware: `/health/details`, `/metrics` and, in the
  Worker, `/health/live` and `/health/ready`. Every other path there returns 404.
- The pipeline is plain middleware (`MapWhen` on the local port), not routing. Endpoints mapped inside a branch end up in the
  routes of the public pipeline too.
- The port is chosen by the connection, not by the `Host` header, which a client could forge.
- In the API the port is off unless configured. Kestrel has to listen on it as well (`ASPNETCORE_HTTP_PORTS="8080;8081"`).
- A port rather than a protected path, because:
  - Prometheus needs no credentials;
  - the port is never published (Compose keeps it inside its network);
  - a mistake in one authorization rule cannot expose it.

**Public health says only the status.**
- `/health/live` and `/health/ready` return `{"status": ...}`. Check names, descriptions and timings are on the management port.
- Descriptions are fixed texts, never exception messages.

**The Worker is a web host.**
- `WebApplication` with Kestrel listening only on the management port (8081 by default). The work still runs in hosted services.
- Its image moves from the .NET runtime to the ASP.NET Core runtime.

**A heartbeat in the database.**
- Each worker process writes `worker_heartbeats` every 15 s.
- The API reports the newest heartbeat as the check `worker`:
  - *degraded* (still 200) when it is older than 90 s or missing, because the API itself still works;
  - not *unhealthy*: that would take the API out of a load balancer because of the Worker.
- The Worker is *unhealthy* while its own heartbeat does not reach the database.

**OpenTelemetry.**
- Meters `Pingra.*`, ASP.NET Core and Npgsql, exported to Prometheus on the management port. Histograms in seconds get
  buckets for seconds (the SDK's defaults are for milliseconds).
- Tracing and the OTLP exporter exist only when `Telemetry:OtlpEndpoint` is set. Without it no `TracerProvider` is built and
  nothing leaves the process.
- Outgoing HTTP is not instrumented: those are the targets and webhooks of tenants.
- Query strings are removed from server spans.
- The gauges that need the database (outbox, rollup lag) are read by a loop every 15 s, so a scrape never runs a query.

**JSON logs outside Development.**
- Serilog's `JsonFormatter` writes one object per line, with every property, `CorrelationId` included.
- The scrubber already cleaned properties. The formatter now also cleans exception texts, which no enricher reaches.
- The sinks moved from `appsettings.json` into code, so the format follows the environment.

**Shared code.** The management pipeline, the health writers and the telemetry setup live in `Pingra.Infrastructure.Hosting`,
which now references the ASP.NET Core framework. One implementation serves both hosts; the alternative was a copy in each.

## Consequences

- Operators get health details and metrics without any of it being public. A deployment has to open the management port to
  its scraper and must not publish it.
- A Worker can now be checked by an orchestrator (`/health/ready` on 8081).
- The heartbeat proves that the process can write to the database, not that every loop makes progress. The start delay of
  checks, the outbox age and the rollup lag show that.
- The Prometheus exporter for ASP.NET Core is only published as a beta (`1.21.0-beta.1`).
- Infrastructure depends on ASP.NET Core. Domain and Application do not.
