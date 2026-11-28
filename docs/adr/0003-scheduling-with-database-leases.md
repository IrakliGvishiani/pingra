# ADR 0003: Scheduling with database leases and SKIP LOCKED

- Status: Accepted
- Date: 2026-11-28

## Context

Monitors must be checked on their interval by one or more worker instances. Two workers must never check the
same monitor at the same time, and a crashed worker must not leave its monitors unchecked forever. Common
options are a message broker (RabbitMQ, Kafka), a scheduler library with its own storage, or the database we
already have.

## Decision

Schedule through the `monitors` table itself. Each monitor has `next_run_at`, `lease_owner` and `lease_until`.
Every worker polls and atomically claims a small batch of due monitors:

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

After the check, one transaction stores the result, updates state and incidents, writes outbox rows, sets the
next `next_run_at` (with a small jitter) and clears the lease.

## Consequences

- No extra infrastructure: scheduling is transactional together with the result and incident updates.
- A crashed worker's monitors are picked up again after the lease expires.
- Horizontal scaling works by adding worker instances; `SKIP LOCKED` keeps them from blocking each other.
- Polling adds a small latency (the poll interval) and steady database load. Both are acceptable at the
  target scale and need the partial index `monitors (next_run_at) WHERE NOT is_paused`.
- Correctness must be proven by concurrency tests on a real PostgreSQL (several workers, many monitors).
