/*
 * C4 model of Pingra (Structurizr DSL). Rendered as Mermaid in README.md next to this file; scripts/check-docs.mjs checks that
 * every view below has a rendering there. Render this file with Structurizr Lite or the Structurizr CLI.
 */
workspace "Pingra" "Uptime and API monitoring: scheduled HTTP checks, incidents, alerts, public status pages." {

    model {
        member = person "Member" "Works in an organization: monitors, alert channels, status pages, API keys."
        visitor = person "Status page visitor" "Reads a published status page without an account."
        operator = person "Operator" "Runs Pingra: deploys it, reads health and metrics."

        program = softwareSystem "Customer program" "A CI pipeline or script of a customer, with an API key." "External"
        targets = softwareSystem "Monitored endpoints" "The HTTP endpoints of customers that Pingra checks." "External"
        receivers = softwareSystem "Webhook receivers" "Endpoints of customers that receive signed alerts." "External"
        smtp = softwareSystem "Email server" "Sends account mails and alert mails (SMTP; Mailpit locally)." "External"
        metrics = softwareSystem "Prometheus and Grafana" "Scrape and show the metrics (optional compose profile)." "External"

        pingra = softwareSystem "Pingra" "Checks HTTP endpoints on a schedule, tracks uptime and response times, opens incidents, sends alerts, publishes status pages." {
            web = container "Web client" "The application and the public status pages, served by nginx with a strict Content Security Policy. Passes /api/ on, so browser and API share one origin." "Angular 22, nginx"
            api = container "API" "REST API for members (JWT and refresh cookie), programs (API keys) and status pages (public, cached). Rate limits, row level security." ".NET 10, ASP.NET Core minimal APIs"
            worker = container "Worker" "Runs the checks, the incident state machine, the alert outbox, rollups and retention. Any number of instances." ".NET 10, hosted services" {
                scheduler = component "Check scheduler" "Claims due monitors with FOR UPDATE SKIP LOCKED and a lease, runs a bounded number at once (CheckRunnerService, ClaimLoop, LeaseStore)." "C#"
                checker = component "Checker" "Sends the HTTP check through a connector that refuses private addresses and blocked ports at connect time (RunCheck, HttpCheckExecutor, GuardedConnector)." "C#"
                incidents = component "Incident state machine" "Records the result, moves the monitor between Up and Down, opens and resolves incidents and writes outbox rows, all in one transaction (CompleteCheck, Monitor, IncidentTracker, AlertEnqueuer)." "C#"
                dispatcher = component "Outbox dispatcher" "Claims due deliveries with a lease, sends them at least once by email or signed webhook, retries with growing pauses (AlertDispatcherService, DeliveryJob, EmailAlertSender, WebhookAlertSender)." "C#"
                rollups = component "Rollups" "Rolls raw results up into hours and days with a mergeable latency histogram, behind a watermark, one worker at a time (RollupService, RollupRun)." "C#"
                maintenance = component "Maintenance" "Retention in batches, the heartbeat, the gauges, and the gate that waits for migrations (RetentionService, HeartbeatService, GaugeService, SchemaGate)." "C#"
                management = component "Management port" "Health and /metrics on port 8081, never published (Kestrel, OpenTelemetry Prometheus exporter)." "ASP.NET Core"
            }
            database = container "Database" "Tenants, monitors, results, rollups, incidents, the outbox, heartbeats. Row level security for every tenant table." "PostgreSQL 19" "Database"
            redis = container "Redis" "Public status page cache and the signals that invalidate it; rate limit buckets. Nothing that cannot be lost." "Redis 8" "Database"
        }

        member -> web "Uses" "HTTPS"
        visitor -> web "Reads status pages" "HTTPS"
        program -> api "Reads and changes monitors, reads results and incidents" "HTTPS, API key"
        operator -> metrics "Watches"
        operator -> pingra "Deploys and configures"

        web -> api "Calls /api/" "HTTP (same origin)"
        api -> database "Reads and writes, as a login without owner rights" "SQL"
        api -> redis "Caches status pages, takes rate limit tokens" "RESP"
        api -> smtp "Sends account mails" "SMTP"
        worker -> database "Claims work, records results, writes and reads the outbox" "SQL"
        worker -> redis "Signals status page changes" "RESP"
        worker -> targets "Checks" "HTTP(S)"
        worker -> receivers "Sends signed alerts" "HTTPS"
        worker -> smtp "Sends alert mails" "SMTP"
        metrics -> api "Scrapes the management port" "HTTP"
        metrics -> worker "Scrapes the management port" "HTTP"

        scheduler -> database "Claims due monitors (SKIP LOCKED, lease)" "SQL"
        scheduler -> checker "Runs a claimed monitor"
        checker -> targets "Sends the check" "HTTP(S)"
        checker -> incidents "Hands over the outcome"
        incidents -> database "Result, state, incident and outbox rows in one transaction" "SQL"
        incidents -> redis "Bumps the version of affected status pages, after the commit" "RESP"
        dispatcher -> database "Claims due deliveries, records each attempt" "SQL"
        dispatcher -> receivers "Signed webhooks" "HTTPS"
        dispatcher -> smtp "Alert mails" "SMTP"
        rollups -> database "Raw results to hourly and daily rollups" "SQL"
        maintenance -> database "Deletes in batches, writes the heartbeat, reads the gauges" "SQL"
        metrics -> management "Scrapes" "HTTP"
    }

    views {
        systemContext pingra "context" "Who uses Pingra and what it talks to." {
            include *
            autoLayout lr
        }

        container pingra "containers" "The deployable parts of Pingra." {
            include *
            autoLayout lr
        }

        component worker "worker-components" "Inside the Worker." {
            include *
            autoLayout lr
        }

        styles {
            element "Person" {
                shape Person
            }
            element "External" {
                background #999999
                color #ffffff
            }
            element "Database" {
                shape Cylinder
            }
        }
    }
}
