# Plans

Every organization has exactly one plan. A plan is a row of the `plans` table and sets the limits of the organization. There is
no payment in Pingra: a platform admin assigns plans (docs/role-matrix.md, docs/operations.md). New organizations start on Free.

## The plans

| Limit | Column | Free | Pro | Where it is enforced |
|---|---|--:|--:|---|
| Monitors (paused ones count) | `max_monitors` | 5 | 50 | creating a monitor (`403 plan_limit_reached`) |
| Shortest check interval | `min_interval_seconds` | 300 s | 30 s | creating a monitor, or changing its interval (`400 interval_below_plan_minimum`) |
| Raw check results are kept | `raw_retention_days` | 7 days | 30 days | the retention job of the Worker, on each run |
| Alert channels (disabled ones count) | `max_channels` | 1 | 10 | creating a channel (`403 plan_limit_reached`) |
| API keys (revoked ones do not count, expired ones do until revoked) | `max_api_keys` | 1 | 10 | creating a key (`403 plan_limit_reached`) |
| Status pages (unpublished ones count) | `max_status_pages` | 1 | 5 | creating a status page (`403 plan_limit_reached`) |
| Requests per minute of all API keys together | `api_requests_per_minute` | 60 | 600 | every request with a key (`429 rate_limited`, ADR 0019) |
| Request runner: runs per minute of all members together | `request_runs_per_minute` | 10 | 60 | every run (`429 rate_limited`, ADR 0023) |
| Request runner: runs per day of all members together | `request_runs_per_day` | 100 | 2,000 | every run (`429 rate_limited`; a bucket that refills over 24 hours) |
| Request runner: runs kept in the history | `request_history_size` | 20 | 200 | every run; older runs are deleted (docs/request-runner.md) |

The values are seeded by a migration from `Plan.Seed` (`src/Pingra.Domain/Organizations/Plan.cs`); the ids are fixed, so
`organizations.plan_id` can refer to them. A `403 plan_limit_reached` carries `limit` and `usage`. Hourly and daily rollups are
kept independently of the plan (hourly rows 90 days, daily rows 400 days, both configurable), and raw results are never
deleted before they are rolled up
([retention](retention.md)).

## Assigning a plan

```http
GET   /api/v1/admin/plans                                   # the plans with their limits
GET   /api/v1/admin/organizations?page=1&pageSize=20        # every organization, newest first
PATCH /api/v1/admin/organizations/{organizationId}/plan     # body: { "plan": "Pro" } or { "plan": "<plan id>" }
```

- The name is matched without regard to case. An unknown or empty plan is `400 validation_failed` with the field `plan`
  (`unknown_plan` or `required`); an unknown organization is `404 organization_not_found`.
- The answer is the row of the list: id, name, slug, plan id and name, the email address of the first owner, the number of
  monitors and the creation time.
- Every change is written to the audit log of the organization: action `organization.plan_changed`, the admin as the user,
  details `"<old> -> <new>"`. Assigning the plan the organization already has changes and records nothing.
- In the web app: `/admin` (only for platform admins; the link is in the user menu), with a confirmation before each change.

## A plan change applies to the next request

Nothing caches a plan. Every check reads the plan of the organization from the database when it needs it: the creation of a
monitor, channel, key or status page, an interval change, the request limit of every request with a key, the limits and the history size of every run of the request runner, and every run
of the retention job. No restart and no sign-in is needed, and the tests check this for each of them.

The request limit of an organization is a token bucket in Redis (ADR 0019). Its stored state is only meaningful for the size it was
written with, so each size has its own state: after a plan change the bucket of the new size starts full. A downgrade from 600
to 60 thus allows at most 60 requests at once, and then 60 per minute; before this was fixed, the old state made every request of
the organization wait for up to a minute.

## Downgrades

A downgrade can leave an organization above the limits of its new plan, for example with 12 monitors on Free. Pingra then:

- **deletes nothing and pauses nothing**: monitors, channels, API keys, status pages and their history stay, and keep working;
- **refuses new creations above the new limits**: with 12 monitors on Free, creating a monitor is refused until fewer than 5 are
  left, in the same way for channels, keys and status pages;
- **keeps an interval below the new minimum until it is changed**: such a monitor can still be renamed or edited, but a changed
  interval must meet the new minimum. It is deliberately not shortened or slowed down behind the user's back;
- **applies the new retention from the next run**: raw results older than the new number of days are deleted by the retention job
  (rollups stay), which is the one way a downgrade removes data, and it is what the plan says;
- **applies the new request limit from the next request** (see above), and the new runner limits from the next run. A smaller
  history is trimmed to its new size by the next run of the request runner, and older runs are deleted by the retention job.

An upgrade raises every limit at the next request.

Why not delete or pause what is above the limit: a plan change is an administrative act, often a mistake or a temporary state,
and whatever is removed cannot be restored. Refusing growth is enough to bring the organization back within its plan over time,
and the owner decides what to remove. This is the same rule as for an interval after a downgrade.

## Who can change a plan

Only a platform admin, checked against the database on every request; not an Owner of the organization, not an API key. See
docs/role-matrix.md for the matrix and docs/operations.md for how a user becomes a platform admin.
