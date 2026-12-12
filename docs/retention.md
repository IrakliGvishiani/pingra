# Retention

The retention loop of the Worker (`Worker:Retention:Interval`, one hour by default) deletes what is old enough. One worker
at a time holds the job (`worker_jobs`, lease `Retention:Lease`). Deletes run inside the tenant of each organization, in batches
(ADR 0015). Every run logs the number of rows for each kind, also in a dry run.

| What | Kept | Setting |
|---|---|---|
| Raw check results | The days of the plan (Free 7, Pro 30), **and never before they are rolled up** (see below) | `plans.raw_retention_days` |
| Hourly rows of `check_rollups` (one table with hourly and daily rows) | 90 days | `Retention:HourlyRollupDays` (at least 2) |
| Daily rows of `check_rollups` | 400 days | `Retention:DailyRollupDays` (at least 90) |
| Messages that were sent or are dead | 30 days after they were written | `Retention:DeliveryDays` |
| Test messages that were sent or are dead | 7 days | `Retention:TestDeliveryDays` |
| Resolved incidents, with their messages | 400 days after they were resolved | `Retention:ResolvedIncidentDays` (at least 90) |
| Open incidents, messages that wait | Always | |
| Runs of the request runner (also limited to the newest N of the plan, docs/request-runner.md) | The days of the plan, as raw check results, without waiting for rollups | `plans.raw_retention_days` |
| Expired refresh and one-time tokens | 1 day after they expired | `Retention:ExpiredTokenDays` |
| Accounts that were never confirmed | 14 days after registration | `Retention:UnconfirmedAccountDays` |

## Raw results and rollups

Rollups (ADR 0014) store a watermark: every raw result before it is rolled up. Each run of the rollups computes again from one hour
(`Rollups:Trailing`) before the watermark, so that results that are written late still count. Raw results are deleted only before that
hour: **`min(now − plan days, hour of (watermark − trailing))`**. As long as there is no watermark (rollups never ran), no raw result is
deleted at all.

## Incidents and the status page

The status page shows 90 days of incidents and of daily uptime. Resolved incidents and daily rollups are therefore kept at least
90 days. The settings refuse anything shorter.

## Unconfirmed accounts

An account that was never confirmed is deleted after 14 days, with the organizations that only it belongs to and that have no monitors, no
channels and no invitations. An account that belongs to an organization with other members or with content stays, and stays in the log
count as not deleted. (The application does not let an unconfirmed account create an organization. This covers data from before that
rule.)

## Settings

| Setting | Default | |
|---|---|---|
| `Retention:DryRun` | false | Count instead of delete |
| `Retention:BatchSize` | 5000 | Rows in one statement |
| `Retention:PauseBetweenBatches` | 200 ms | |
| `Retention:MaxBatchesPerTarget` | 100 | For each kind and organization in one run. The rest follows in the next run |
| `Retention:Lease` | 10 min | |
| `Rollups:Settle` | 2 min | Results younger than this wait for the next run |
| `Rollups:Trailing` | 1 h | Computed again in every run |
| `Rollups:HoursPerBatch` | 6 | New hours in one batch |
| `Rollups:MaxBatchesPerRun` | 100 | |
| `Rollups:Lease` | 5 min | Renewed after every batch |
| `Worker:Rollups:Interval` | 1 min | |
