# ADR 0014: Rollups with a fixed latency histogram

- Status: Accepted
- Date: 2026-12-03

## Context

Charts over 7, 30 or 90 days cannot read raw results: 1,000 monitors checked every minute write about 1.4 million rows a day. Phase 5
adds rollups for each monitor and hour, and for each monitor and day. They must answer uptime, average, minimum and maximum, and the
percentiles p50, p95 and p99. Days must come from hours, because raw results are deleted after a few days (docs/retention.md).

Counts, sums, minimum and maximum add up. Percentiles do not: the p95 of a day is not the average or the maximum of the p95 of its hours.
Whatever a rollup keeps about latency has to be mergeable.

## Decision

Rollups are one table with hourly and daily rows (`check_rollups`, `granularity` Hour or Day). Every rollup keeps a **histogram with fixed buckets**: the number of response times in each bucket, as an `integer[]` column.

- Bucket 0 is below 1 ms. After that each bound is the previous one times 1.15, rounded up to a whole millisecond and at least one more:
  1, 2, 3, …, 7, 9, 11, 13, 15, 18, … up to the first bound above 60,000 ms. The last bucket has no upper end. That gives
  70 buckets (the last bound is 61,068 ms), 280 bytes of counts per row.
- The bounds are code (`LatencyHistogram.Bounds`), not data. Changing them makes old rows unreadable: it would be a new column and
  a recomputation from raw results, as far as they are still there.
- Merging is adding the counts bucket by bucket: a day is exactly the sum of its hours.
- A percentile uses the nearest-rank definition of the raw statistics (the value below which at least p % of the values lie). It takes
  the bucket in which that rank falls and returns its middle, kept between the smallest and largest value that were seen.

**Error bound.** A bucket from `low` to `high` (inclusive) is at most `low × 1.15` wide. The middle is at most half of that from any
value in the bucket: at most 7.5 % of the true value. Buckets up to 7 ms hold one value each, so small values are exact. Above
60 seconds (beyond every timeout) the estimate is the lower bound of the last bucket, kept within the maximum that was seen. The unit
tests compare estimates with the exact nearest rank on random data and allow exactly this bound.

**Uptime** is not estimated: successes and counted checks are stored as counts (docs/spec.md, 6.5).

**What is stored for each row:** total results, counted results, successes, failures, failed results by error type (`jsonb`), the
count, sum, minimum and maximum of the response times, and the histogram.

## Alternatives

- **The p95 of each hour, averaged or maximized for a day.** Wrong by an unknown amount, in both directions.
- **t-digest, HDR histogram or DDSketch.** More precise for the same size, but needs a library or its own code in Domain, and the merge
  is no longer a plain sum that SQL could do. DDSketch is close to this ADR: logarithmic buckets with a relative error. Our fixed bounds
  are the simplest form of it.
- **`percentile_cont` over raw rows for every chart** (the first idea of the spec). Exact, but only while raw rows exist, and slow over
  long ranges.
- **Keeping all response times of a day as an array.** Exact and mergeable, but grows with the number of checks.

## Consequences

- Percentiles of rollups can differ by up to 7.5 % from the raw statistics of the last 24 hours. The chart API says which resolution it used,
  and the web client says so under the chart (docs/spec.md, 6.5).
- A rollup row is about 400 bytes. 1,000 monitors make 24,000 hourly rows a day, about 10 MB a day before indexes.
- Days are cut in UTC. Organizations in other time zones see days that start at another local hour.
