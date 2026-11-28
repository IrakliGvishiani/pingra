# ADR 0002: PostgreSQL as the database

- Status: Accepted
- Date: 2026-11-28

## Context

Pingra needs a transactional source of truth for tenants, monitors, results, incidents and an alert outbox.
Several core mechanisms depend on database features: concurrent job claiming by many workers, percentile
statistics over response times, flexible JSON columns (monitor headers, alert payloads), tenant isolation
inside the database, and partitioning for a fast-growing results table (about 1.4 million rows per day at
1,000 monitors with one check per minute). SQL Server was used in an earlier project.

## Decision

Use PostgreSQL (latest stable major, currently 19) with EF Core and the Npgsql provider.

- `FOR UPDATE SKIP LOCKED` for lease and outbox claiming (ADR 0003, ADR 0004).
- `percentile_cont(0.95)` for p95 response times in rollups.
- `jsonb` for headers and alert payloads.
- Row-level security as defense in depth for multi-tenancy (ADR 0006).
- Declarative partitioning as a later option for `check_results`.
- Conventions: snake_case names, `timestamptz` for every instant, UUIDv7 primary keys.

## Consequences

- All required features are available in one open-source database, in Docker for local development and in
  Testcontainers for integration tests on the real engine.
- Learning a second relational database is part of the portfolio goal.
- Some queries use PostgreSQL-specific SQL, which ties the code to PostgreSQL. This is accepted.
