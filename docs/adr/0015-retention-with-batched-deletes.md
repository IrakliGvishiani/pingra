# ADR 0015: Retention with batched deletes, not time partitions

- Status: Accepted
- Date: 2026-12-03

## Context

Raw results grow by about 1.4 million rows a day at 1,000 monitors with one check a minute. They are kept per plan (7 or 30 days), then
only rollups remain. Old rows can go in two ways: `DELETE` in batches, or a table partitioned by time where an old partition is dropped as
a whole.

## Decision

**Batched deletes now.** The maintenance loop of the Worker (`RetentionRun`) works one organization after the other, inside its tenant,
and deletes at most `Retention:BatchSize` rows (5,000) by id in one statement, with a pause in between and at most
`Retention:MaxBatchesPerTarget` batches per run. The rest follows in the next run.

- Every statement is short: a lock on a few thousand rows, no long transaction, no lock on the table.
- The same code covers every kind of row (rollups, messages, incidents, tokens), also those with conditions that are not a time range
  (only `Sent` and `Dead` messages, only resolved incidents).
- Plans differ: each organization has its own cutoff. Partitions are cut by time for everyone.
- Raw results are deleted only before the time from which rollups are computed again (`RollupSchedule.RawDeletableBefore`). A partition
  would have to wait for the same watermark anyway.
- Safe to repeat and safe in parallel: the second worker that deletes a row deletes nothing. A lease keeps it to one worker at a time
  in normal operation.

## When partitioning is worth it

- When deletes cannot keep up: at about 1.4 million rows a day, 5,000 rows per batch with 200 ms pause is about 300 batches, a few
  minutes of work per day. Ten times the volume, or a slow disk, makes it hours.
- When vacuum cannot keep up: every deleted row is a dead tuple until vacuum removes it, and the table and its indexes grow in between.
  Dropping a partition leaves nothing behind.
- When most queries cover a range of time: the planner can then skip whole partitions.

Then `check_results` becomes a table partitioned by `checked_at` (by day or week), with partitions created ahead by the maintenance
loop. Retention drops partitions that are entirely older than the longest plan and also older than the rollup watermark, and deletes in
batches only inside the newest expired partition for shorter plans. That needs a primary key that contains `checked_at`, and a migration
that copies the table. It is worth it from roughly ten million new rows a day, or as soon as vacuum shows that it falls behind.

## Consequences

- After large deletes the table has dead tuples until autovacuum runs. The scale check (docs/scale-check.md) measures the effect.
- A run that does not finish (too many rows) is not an error: the next run continues. The logs show the counts per table.
- `Retention:DryRun` counts instead of deleting, to try settings on real data.
