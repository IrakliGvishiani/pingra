# ADR 0004: Transactional outbox for alert delivery

- Status: Accepted
- Date: 2026-11-28

## Context

When a monitor goes down or recovers, Pingra opens or resolves an incident and must notify the configured
channels (email, signed webhook). Sending directly from the check transaction is unsafe: the transaction can
roll back after a message was sent, or commit while sending fails. External endpoints are slow and
unreliable and need retries.

## Decision

Write alerts to an `alert_deliveries` table (the outbox) in the same transaction that opens or resolves the
incident. A separate alert dispatcher loop in the worker claims pending rows with `FOR UPDATE SKIP LOCKED`,
sends them and records the result. Failed sends are retried with exponential backoff; after a maximum number
of attempts a row becomes `Dead` and is visible in the UI. Each delivery has a stable id that is sent to
receivers for idempotency.

## Consequences

- An incident and its alert rows commit atomically: no lost and no phantom alerts.
- Retries are safe and observable; the delivery history doubles as an audit trail.
- Delivery is at-least-once. Receivers can deduplicate with the delivery id; two dispatchers never claim the
  same row thanks to `SKIP LOCKED` (to be proven by tests).
- Alerts are sent with a small delay (the dispatcher's poll interval).
