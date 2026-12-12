# Architecture decision records

One file per decision, numbered in order. A decision that changed later is amended in its own file, with the date, and the new
decision gets its own record.

| ADR | Decision | Status |
| --- | --- | --- |
| [0001](0001-monorepo.md) | Monorepo | Accepted |
| [0002](0002-postgresql.md) | PostgreSQL as the database | Accepted |
| [0003](0003-scheduling-with-database-leases.md) | Scheduling with database leases and `SKIP LOCKED` | Accepted |
| [0004](0004-outbox-for-alerts.md) | Transactional outbox for alert delivery | Accepted |
| [0005](0005-modular-monolith.md) | Modular monolith, not microservices | Accepted |
| [0006](0006-multi-tenancy.md) | Multi-tenancy with a shared schema | Accepted (amended by 0020) |
| [0007](0007-uuidv7-and-timestamptz.md) | UUIDv7 ids and `timestamptz` | Accepted |
| [0008](0008-refresh-token-cookie.md) | Rotating refresh token in an HttpOnly cookie | Accepted |
| [0009](0009-engineering-standards.md) | Engineering standards: pragmatic OOP and SOLID | Accepted |
| [0010](0010-secret-encryption.md) | AES-256-GCM with versioned keys for stored secrets | Accepted |
| [0011](0011-one-class-per-use-case.md) | One class per use case, no mediator | Accepted |
| [0012](0012-check-execution.md) | Check execution and the SSRF defense | Accepted |
| [0013](0013-outbox-delivery-and-webhook-signing.md) | Outbox delivery semantics and webhook signing | Accepted |
| [0014](0014-rollups-with-a-fixed-latency-histogram.md) | Rollups with a fixed latency histogram | Accepted |
| [0015](0015-retention-with-batched-deletes.md) | Retention with batched deletes, not time partitions | Accepted |
| [0016](0016-caching-and-abuse-protection-of-public-status-pages.md) | Caching and abuse protection of public status pages | Accepted (cache and rate limit amended in phase 6) |
| [0017](0017-public-status-read-model-and-narrow-tenant-bypass.md) | A public read model for status pages and one narrow tenant bypass | Accepted |
| [0018](0018-api-keys.md) | API keys | Accepted |
| [0019](0019-rate-limiting-with-gcra-on-redis.md) | Rate limiting with GCRA on Redis, with an in-process fallback | Accepted (per-user limit added in phase 6) |
| [0020](0020-row-level-security.md) | Row level security below the query filters | Accepted |
| [0021](0021-web-security-headers-and-same-origin.md) | Security headers of the web client, one origin, no CORS | Accepted |
| [0022](0022-observability-and-the-management-port.md) | Observability behind a management port | Accepted |
| [0023](0023-request-runner.md) | The request runner, and why its history keeps no secrets | Accepted |
