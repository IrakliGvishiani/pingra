# Architecture

The C4 model is in [workspace.dsl](workspace.dsl) (Structurizr DSL). The diagrams below are the same three views written as
Mermaid, so that GitHub shows them. `node scripts/check-docs.mjs` fails when a view of the DSL has no diagram here. When the model
changes, change both.

Decisions behind the diagrams: [ADR index](../adr/README.md). The database schema: [data model](data-model.md).

## System context

<!-- view: context -->
```mermaid
C4Context
  title Pingra: system context
  Person(member, "Member", "Works in an organization: monitors, alert channels, status pages, API keys")
  Person(visitor, "Status page visitor", "Reads a published status page without an account")
  Person(operator, "Operator", "Runs Pingra, reads health and metrics")
  System_Ext(program, "Customer program", "CI pipeline or script with an API key")
  System(pingra, "Pingra", "Checks HTTP endpoints on a schedule, opens incidents, sends alerts, publishes status pages")
  System_Ext(targets, "Monitored endpoints", "HTTP endpoints of customers")
  System_Ext(receivers, "Webhook receivers", "Receive signed alerts")
  System_Ext(smtp, "Email server", "SMTP; Mailpit locally")
  System_Ext(metrics, "Prometheus and Grafana", "Optional compose profile")

  Rel(member, pingra, "Uses", "HTTPS")
  Rel(visitor, pingra, "Reads status pages", "HTTPS")
  Rel(program, pingra, "Monitors, results, incidents", "HTTPS, API key")
  Rel(operator, metrics, "Watches")
  Rel(pingra, targets, "Checks", "HTTP(S)")
  Rel(pingra, receivers, "Sends signed alerts", "HTTPS")
  Rel(pingra, smtp, "Sends mails", "SMTP")
  Rel(metrics, pingra, "Scrapes the management ports", "HTTP")
```

## Containers

<!-- view: containers -->
```mermaid
C4Container
  title Pingra: containers
  Person(member, "Member")
  Person(visitor, "Status page visitor")
  System_Ext(program, "Customer program", "API key")
  System_Ext(targets, "Monitored endpoints")
  System_Ext(receivers, "Webhook receivers")
  System_Ext(smtp, "Email server")
  System_Ext(metrics, "Prometheus and Grafana")

  System_Boundary(pingra, "Pingra") {
    Container(web, "Web client", "Angular 22, nginx", "Strict CSP; passes /api/ on: one origin, no CORS")
    Container(api, "API", ".NET 10, ASP.NET Core", "JWT and refresh cookie, API keys, public status pages, rate limits")
    Container(worker, "Worker", ".NET 10 hosted services", "Checks, incidents, alert outbox, rollups, retention; any number of instances")
    ContainerDb(database, "Database", "PostgreSQL 19", "Row level security for every tenant table")
    ContainerDb(redis, "Redis", "Redis 8", "Status page cache and signals, rate limit buckets")
  }

  Rel(member, web, "Uses", "HTTPS")
  Rel(visitor, web, "Reads status pages", "HTTPS")
  Rel(program, api, "Calls", "HTTPS, API key")
  Rel(web, api, "/api/", "HTTP, same origin")
  Rel(api, database, "Reads and writes as a non-owner login", "SQL")
  Rel(api, redis, "Cache, rate limits", "RESP")
  Rel(api, smtp, "Account mails", "SMTP")
  Rel(worker, database, "Claims work, records results, outbox", "SQL")
  Rel(worker, redis, "Signals status page changes", "RESP")
  Rel(worker, targets, "Checks", "HTTP(S)")
  Rel(worker, receivers, "Signed alerts", "HTTPS")
  Rel(worker, smtp, "Alert mails", "SMTP")
  Rel(metrics, api, "Scrapes :8081", "HTTP")
  Rel(metrics, worker, "Scrapes :8081", "HTTP")
```

## Components of the Worker

<!-- view: worker-components -->
```mermaid
C4Component
  title Pingra Worker: components
  ContainerDb(database, "Database", "PostgreSQL")
  ContainerDb(redis, "Redis", "Redis")
  System_Ext(targets, "Monitored endpoints")
  System_Ext(receivers, "Webhook receivers")
  System_Ext(smtp, "Email server")
  System_Ext(metrics, "Prometheus")

  Container_Boundary(worker, "Worker") {
    Component(scheduler, "Check scheduler", "CheckRunnerService, ClaimLoop, LeaseStore", "Claims due monitors with FOR UPDATE SKIP LOCKED and a lease")
    Component(checker, "Checker", "RunCheck, HttpCheckExecutor, GuardedConnector", "HTTP check; refuses private addresses and blocked ports at connect time")
    Component(incidents, "Incident state machine", "CompleteCheck, Monitor, IncidentTracker", "Result, state, incident and outbox rows in one transaction")
    Component(dispatcher, "Outbox dispatcher", "AlertDispatcherService, DeliveryJob, senders", "At least once by email or signed webhook, with retries")
    Component(rollups, "Rollups", "RollupService, RollupRun", "Hours and days with a mergeable latency histogram, behind a watermark")
    Component(maintenance, "Maintenance", "Retention, Heartbeat, Gauges, SchemaGate", "Batched deletes, heartbeat, gauges, waits for migrations")
    Component(management, "Management port", "Kestrel on 8081", "Health and /metrics, never published")
  }

  Rel(scheduler, database, "Claims due monitors", "SQL")
  Rel(scheduler, checker, "Runs a claimed monitor")
  Rel(checker, targets, "Sends the check", "HTTP(S)")
  Rel(checker, incidents, "Hands over the outcome")
  Rel(incidents, database, "One transaction", "SQL")
  Rel(incidents, redis, "Bumps status page versions after the commit", "RESP")
  Rel(dispatcher, database, "Claims deliveries, records attempts", "SQL")
  Rel(dispatcher, receivers, "Signed webhooks", "HTTPS")
  Rel(dispatcher, smtp, "Alert mails", "SMTP")
  Rel(rollups, database, "Raw results to rollups", "SQL")
  Rel(maintenance, database, "Deletes, heartbeat, gauges", "SQL")
  Rel(metrics, management, "Scrapes", "HTTP")
```

## How a failure becomes an alert

1. The **scheduler** of any Worker claims a monitor that is due. `FOR UPDATE SKIP LOCKED` and a lease that ends after the
   timeout plus a margin mean that two workers never check the same monitor at once
   ([ADR 0003](../adr/0003-scheduling-with-database-leases.md)).
2. The **checker** sends the request. The connector resolves the host itself and refuses private, loopback and link-local
   addresses and blocked ports when it connects, so a DNS answer that changes between validation and connection does not
   help an attacker ([ADR 0012](../adr/0012-check-execution.md), [SSRF](../ssrf.md)).
3. The **incident state machine** records the result, counts consecutive failures, takes the monitor Down, opens an incident
   and writes one outbox row per alert channel, in one transaction. If the transaction fails, nothing of it happened. A late
   result of a lost lease or of old settings is discarded ([ADR 0004](../adr/0004-outbox-for-alerts.md)).
4. After the commit it bumps the version of affected status pages in Redis. If Redis fails, only that is skipped and counted
   (`pingra_status_pages_signal_failures_total`); the cache expires after 30 s anyway
   ([ADR 0016](../adr/0016-caching-and-abuse-protection-of-public-status-pages.md)).
5. The **outbox dispatcher** of any Worker claims the delivery with a lease and sends it: email, or a webhook signed with HMAC
   and a timestamp. A failed attempt is retried after 30 s, 2 min, 10 min, 1 h and 6 h. Delivery is at least once, with a
   stable delivery id for receivers to drop duplicates ([ADR 0013](../adr/0013-outbox-delivery-and-webhook-signing.md),
   [webhooks](../webhooks.md)).
