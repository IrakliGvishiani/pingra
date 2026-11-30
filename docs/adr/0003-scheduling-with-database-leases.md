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

## Implementation notes (phase 3)

- `LeaseStore` is the only place with this SQL. It returns ids, the organization and the due time, never content. Workers
  claim no more than they can start at once. Polling: `Checks:PollInterval` (1 s), concurrency: `Checks:MaxConcurrency` (10).
- **Tenants.** The query filters stay on in the Worker. A check runs in a scope of its own that enters the organization of the
  monitor (`EnterAsSystem`). An architecture test names the classes that may do this, and the files that may contain raw SQL.
- **Completion** locks the monitor row and lets the monitor decide (`Monitor.CompleteCheck`): without the lease (other owner, or
  expired) nothing is written; when `settings_version` changed, the result is discarded and the monitor is due at once; a result of a monitor
  that was paused meanwhile is kept but changes nothing; a deleted one is ignored.
- **Missed runs** are not caught up. After downtime every monitor runs once, the oldest first.
- **A check that breaks** because of a bug is recorded as `InternalError` and changes neither state nor counters. When reading or
  completing fails (the database is gone), the lease stays, so it is tried again when that ends, and not in a loop.
- **The Worker never migrates.** Its loops wait until the migrations of their version are applied, with one warning in 30 s.
- **Shutdown**: nothing more is claimed, running checks get `Checks:ShutdownGracePeriod` (20 s, shorter than
  `Worker:ShutdownTimeout`), the rest is aborted, and all leases of the worker are released.

### Clock skew

The time is a parameter from `TimeProvider` and not `now()` of the database, so that tests control it. Times that one machine
wrote are therefore compared with the clock of another. Assumption: the clocks of API and workers differ by **less than 10 s**
(NTP). A check ends at most 15 s after the timeout of its monitor, and the lease 30 s after it, so there are 15 s of slack.

Larger differences cost punctuality and duplicate requests, but not correctness:

- A worker whose clock is ahead takes a monitor over while the first one still works. The target is requested twice. Only one
  result counts, because completing needs the lease (owner and time) under the row lock.
- A worker whose clock is behind runs monitors late, and picks up those of a crashed worker late.
- `checked_at` and `next_run_at` are as wrong as the clock of the worker that wrote them, so results of different workers can be
  slightly out of order.
