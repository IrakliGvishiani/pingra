# ADR 0020: Row level security below the query filters

- Status: Accepted
- Date: 2026-12-06

## Context

Tenant isolation (ADR 0006) lives in the application: EF Core query filters on every tenant table, `EnforceTenant` on every
write, architecture tests that pin the few places that skip the filters. All of it fails open in one way: a query that is not
filtered (raw SQL, `IgnoreQueryFilters` in a new place, a filter forgotten for a new table, a bug in a filter) reads or writes
every tenant. The database itself knew nothing about tenants, and the application connected as the owner of the tables.

## Decision

**Two roles.** Migrations run as the owner of the tables (`Database:MigrationConnectionString`). The API and the Worker connect
with `Database:ConnectionString` as a login in the group role `pingra_app`, which owns nothing, is not a superuser and has no
`BYPASSRLS`. Owners are not restricted by policies, `pingra_app` is. `pingra_app` gets `SELECT, INSERT, UPDATE, DELETE` on all
tables (default privileges cover tables of later migrations), only `SELECT` on `__ef_migrations_history`, and no DDL, so it
cannot switch the protection off.

**Policies.** Every table with `organization_id`, and `organizations`, has `ENABLE ROW LEVEL SECURITY` and a policy `tenant`:
`organization_id = (SELECT pingra_tenant()) OR (SELECT pingra_system())` for reading and writing (`WITH CHECK` as well, so a row cannot be moved
into or added to another tenant). `organizations`, `organization_members` and `organization_invitations` also have a read-only
policy `personal`, the same rules as the EF filters for a request outside a tenant: the user's own memberships and
organizations, invitations to the user's e-mail, and the one invitation whose token was presented, with its organization.
Writing always needs a tenant.

**Session settings.** `pingra_tenant()`, `pingra_user()`, `pingra_user_email()`, `pingra_invitation()` and `pingra_system()` read
the settings `pingra.tenant_id`, `pingra.user_id`, `pingra.user_email`, `pingra.invitation` and `pingra.system`. Empty or missing
means "nobody"; a value that is not an id fails the statement instead of matching anything. `RowSecuritySession`, an EF interceptor
per scope, sets all five with `set_config` before a command whenever they differ from what it last sent on that connection. It
forgets what it sent when a connection is opened (it may come from the pool with anything on it) and after a rollback (which takes
back settings made in the transaction). A request pays one extra statement per connection it opens; the tenant cannot change
within a scope (`ICurrentTenant`), so usually no more.

**System path.** `SystemAccess.Open()` sets `pingra.system = on` until it is disposed. Only the reads that must span tenants use
it, the same places that already skip the EF filters and are pinned by architecture tests: the Worker's leases of monitors and
deliveries (`LeaseStore`, `DeliveryLeaseStore`), its directory of organizations and the purge of unconfirmed accounts
(`TenantDirectory`, `AccountPurgeStore`), the lookup of an API key by its prefix (`ApiKeyDirectory`) and of a published status page
by its slug (`PublicStatusReader`). Everything else of the Worker runs inside a tenant (`EnterAsSystem(organizationId)`), as before.

**Migrations.** `MigratePingraDatabaseAsync` uses `Database:MigrationConnectionString` (falls back to `ConnectionString`, which
then must be the owner). The migration creates `pingra_app` if it is missing; the login with its password is created by the
deployment (`deploy/postgres/10-app-role.sh` in Compose, a command in docs/operations.md for existing databases), so no password is in a
migration.

**The EF filters stay.** They give readable queries, a clear error for writes outside the tenant (`EnforceTenant`) and the
architecture tests. RLS is the second line: if both disagree, RLS wins and the result is fewer rows, never more.

## Consequences

- A forgotten filter, raw SQL or a new bypass returns nothing instead of other tenants' rows; a write into another tenant fails.
- A new tenant table needs a policy in its migration. `RowLevelSecurityTests` fails when a table with `organization_id` has none,
  and `pingra_app` can use it at once (default privileges).
- Deployments need two logins. With only the owner's connection string everything still works, without the protection; the
  docs/operations.md says how to create the login.
- Cost: see "Measurements" below.

## Measurements

`RowLevelSecurityCostTests`: two organizations, 5 monitors each, 20,000 results per monitor (200,000 rows), PostgreSQL 19 in a
container, `EXPLAIN (ANALYZE)` after a warm-up. "By hand" is the owner with `organization_id = @a` written into the query.

| Query | By hand | Under the policies |
| --- | --- | --- |
| Latest 50 results of a monitor | cost 37-51, 0.04-0.09 ms, index scan | cost 34-35, 0.06-0.08 ms, index scan |
| Results of a tenant in the last day (7,200 rows) | cost 2,559, 0.74 ms, bitmap index scan | cost 2,806, 1.88 ms, bitmap index scan |
| Monitors of a tenant | cost 1.2, 0.05 ms | cost 1.3, 0.05 ms |

The first version called the functions directly in the policies: PostgreSQL evaluated them for every row, and the second query
took 8.8 ms. In a sub-select (`(SELECT pingra_tenant())`) they run once per statement as an InitPlan; a test checks that every
policy uses them that way. The extra `set_config` costs one round trip per connection a scope opens (`RowSecuritySessionTests`
checks that it is sent once per change, not per command). Indexes are the same as before; every query keeps its index.
