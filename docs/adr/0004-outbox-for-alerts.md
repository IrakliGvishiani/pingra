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

## Implementation notes (phase 4, part A)

- `IncidentTracker` runs inside the transaction of `CompleteCheck`, under the row lock of the monitor. Result, state, incident and
  outbox rows commit together or not at all. `PauseMonitor` takes the same lock, so no incident can stay open on a paused monitor.
- At most one incident of a monitor is open: the flow opens one only when there is none, and `ix_incidents_open` (unique, partial)
  refuses a second one. A channel gets an event of an incident once (unique index on incident, channel and event).
- **No foreign key from `incidents` and `alert_deliveries` to `organizations`.** Changes of the API lock the organization and then the
  monitor. A completion locks the monitor and inserts these rows; the key would make it wait for the organization, which is a
  deadlock. The rows are removed through the monitor instead, and
  what has no monitor is removed explicitly when the organization is deleted. Deliveries survive their channel (ADR 0013).
- A channel that is deleted while a check is ending makes that transaction fail. The lease of the monitor ends and the check is
  repeated.
- The payload is made once, when the row is written. Its monitor URL has no query string.
- An unreadable secret (`ConfigurationError`) is about Pingra and not about the target. It opens no incident. Owners and Admins get one
  message each when it begins (`monitors.config_error_notified_at`), without a channel. Only a result of
  the target ends the episode. An `InternalError` in between does not, otherwise alternating faults would send a message each time.
- When an episode ends, the same group (the Owners and Admins of that moment) gets an all-clear, `ConfigurationFixed`, written in
  the transaction that ends it. The first message says what to do (enter the secret headers again; if that does not help, the
  encryption key may be missing on the server, ADR 0010) and that an all-clear will follow (phase 6, part B).

## Implementation notes (phase 4, part B)

How deliveries are claimed, sent, repeated and signed is [ADR 0013](0013-outbox-delivery-and-webhook-signing.md).
