# ADR 0006: Multi-tenancy with a shared schema

- Status: Accepted
- Date: 2026-11-28

## Context

Pingra serves many organizations (tenants). Data of one organization must never be visible to or changeable
by another. Options are a database per tenant, a schema per tenant, or a shared schema with a tenant column.
The expected number of tenants is high and each one is small.

## Decision

Use one database with a shared schema. Every tenant table carries `organization_id`.

1. The tenant is resolved from the route (`/api/v1/organizations/{orgId}/...`) and checked against the user's
   membership, or against the organization of the API key.
2. EF Core global query filters on every tenant entity restrict queries to the current organization.
3. PostgreSQL row-level security is a second line of defense: the connection sets `app.current_org` and
   policies compare it with `organization_id`.
4. Automated tests try to read and write across tenants, and those attempts must fail.

## Consequences

- Simple operations: one schema, one migration path, cheap tenants.
- A missing filter would be a data leak, so isolation relies on two independent layers (query filters and
  RLS) plus dedicated tests.
- Platform-admin and background jobs that work across tenants need an explicit, audited way to bypass the
  filters.
- Noisy neighbours share resources; plan limits (monitors, minimum interval) keep this under control.

## Amendment (2026-12-06)

Row level security in PostgreSQL now sits below the query filters, and the application connects as a role that owns nothing
([ADR 0020](0020-row-level-security.md)). The filters stay as the first line.
