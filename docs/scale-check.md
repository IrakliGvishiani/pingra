# Scale check

`tests/Pingra.Integration.Tests/ScaleCheck` seeds about 1.4 million results (20 organizations, 50 monitors each, one check every 3 minutes
for 3 days) on a throwaway database, rolls them up, deletes what is older than 2 days, and records `EXPLAIN (ANALYZE, BUFFERS)` of the
main queries. PostgreSQL makes the rows itself (`generate_series`, one organization at a time), so the test process stays small.

It is skipped unless `PINGRA_SCALE=1` is set, and writes its findings to the file in `PINGRA_SCALE_REPORT`:

```bash
dotnet build -c Release
PINGRA_SCALE=1 PINGRA_SCALE_REPORT=/tmp/scale.md tests/Pingra.Integration.Tests/bin/Release/net10.0/Pingra.Integration.Tests \
  -namespace Pingra.Integration.Tests.ScaleCheck -parallelMode none -maxThreads 1
```

## Results

Not measured yet. The first run on the development machine (Docker limited to 1.5 GB) was stopped by its memory guard while seeding,
before it produced a report. No index was added without a measurement.
