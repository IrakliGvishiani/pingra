# Scale check

`tests/Pingra.Integration.Tests/ScaleCheck` seeds 360,250 results (10 organizations, 25 monitors each, one check every 3 minutes for
3 days) on a throwaway database, rolls them up, deletes what is older than 2 days, and records `EXPLAIN (ANALYZE, BUFFERS)` of the
main queries. PostgreSQL makes the rows itself (`generate_series`, one organization of 36,000 rows at a time), so the test process
stays small. Free memory is read before each chunk, and the check stops below 900 MB.

It is skipped unless `PINGRA_SCALE=1` is set, and writes its findings to the file in `PINGRA_SCALE_REPORT`:

```bash
dotnet build -c Release
PINGRA_SCALE=1 PINGRA_SCALE_REPORT=/tmp/scale.md tests/Pingra.Integration.Tests/bin/Release/net10.0/Pingra.Integration.Tests \
  -namespace Pingra.Integration.Tests.ScaleCheck -parallelMode none -maxThreads 1
```

## Results (2026-12-04, development machine, PostgreSQL 19 in Docker with 1.5 GB)

Seeding took 7 s. Free memory never went below 947 MB.

| | Before | After the index `(organization_id, checked_at)` |
|---|---|---|
| Results page of one monitor (20 rows) | 0.07 ms, index on monitor | the same |
| Raw statistics of 24 h (480 rows) | 0.30 ms, index on monitor | the same |
| **Rollup source: one organization, 6 hours (3,000 rows)** | **5.5 ms**: index on monitor for all monitors (501 searches), 30,000 rows read, 27,000 thrown away | **0.98 ms**: index range, exactly 3,000 rows |
| **Retention: one batch of 5,000 rows of one organization** | **20.9 ms**: walk of the primary key, about 264,000 rows thrown away by the filter | **1.6 ms**: index range in time order |
| Backfill of all 360,250 results | 18.6 s (13 batches, 18,250 hourly and 1,000 daily rollups) | 17.0 s |
| A regular run (trailing hour and 5 new minutes) | 1.1 s | 1.4 s |
| Retention of 120,500 rows | 1.4 s | 1.1 s |
| Hourly rollups of one monitor, 7 days | 0.17 ms, primary key | the same |
| Daily rollups of one monitor, 90 days | 0.08 ms, primary key | the same |
| Daily rollups of one organization, 90 days | 0.06 ms, index on organization | the same |

Before, the retention query ordered by `id`; it now orders by `checked_at`, so that it can follow the new index. The index is created
with `CREATE INDEX CONCURRENTLY` outside a transaction, so that it does not block writes on a large table.

## What it means for larger volumes

- **Without the index the rollups grow with the square of the organizations.** Each organization reads the rows of all organizations in
  the window and throws the rest away. With 1,000 organizations and 1,000 monitors at one check a minute that is about 350,000 rows per
  organization per 6-hour batch, 350 million row visits per batch. With the index each organization reads only its own rows: 350,000 in
  total.
- **Without the index each retention batch scans more of the table the larger it is**: here 264,000 rows for 5,000 deletions, at 40 million
  rows (30 days of the volume above) millions for each batch. With the index a batch costs about the same at any size.
- **Backfill throughput is about 20,000 results a second**, limited by the computation and the inserts, not by the database reads. One day
  of 1,000 monitors at one check a minute (1.4 million results) takes about 70 s. A first backfill of 30 days therefore takes about
  35 minutes, spread over runs of `Rollups:MaxBatchesPerRun`.
- **A regular run** recomputes the trailing hour: about 60,000 results at that volume, a few seconds each minute.
- The chart queries read rollups by primary key and stay below a millisecond for one monitor. The Overview reads the rollups of all
  monitors of one organization through `ix_check_rollups_organization_id_granularity_bucket_start`.
- Not measured: vacuum after large deletes, concurrent load from the API while the jobs run, and anything beyond 360,000 rows.
