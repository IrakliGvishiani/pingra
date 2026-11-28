# ADR 0007: UUIDv7 ids and timestamptz

- Status: Accepted
- Date: 2026-11-28

## Context

Ids appear in URLs and are created by several processes (API instances, workers). Sequential integers leak
volume and need a round trip to the database. Random UUIDv4 keys scatter inserts over the whole B-tree.
Timestamps drive scheduling, leases, token expiry and uptime figures, so a time-zone mistake is a functional bug.

## Decision

- Primary keys are UUIDv7 (`Guid.CreateVersion7()`), generated in the application. `check_results` is the
  planned exception: a `bigint` identity, because of its volume.
- Every instant is a `DateTimeOffset` in UTC stored as `timestamptz`. The DbContext configures this for all
  properties by convention. Code takes the time from `TimeProvider`, so tests can control it.

## Consequences

- Inserts are nearly sequential, ids sort by creation time, and entities know their id before they are saved.
- A UUIDv7 reveals its creation time. Ids are identifiers, never secrets: tokens and invitation links use
  random values instead, and authorization never relies on an id being hard to guess.
- Npgsql rejects non-UTC offsets on write, which surfaces mistakes early. PostgreSQL stores microseconds, so
  the last digit of .NET ticks is lost.
