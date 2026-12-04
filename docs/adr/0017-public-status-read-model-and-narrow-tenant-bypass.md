# ADR 0017: A public read model for status pages and one narrow tenant bypass

- Status: Accepted
- Date: 2026-12-04

## Context

Everything else in Pingra is read inside one organization: the tenant comes from the route and membership, and every tenant entity has
a query filter (ADR 0006). A public status page is found by its slug, without an account and without an organization in the route.
Something has to find the page across organizations. At the same time the page must never show unpublished pages, monitors that were
not chosen, data of other organizations, or anything internal (URLs, headers, secrets, causes, ids, channel information).

## Decision

**One bypass, in one file, for one query.** `PublicStatusReader.FindPublishedAsync` is the only place that calls
`IgnoreQueryFilters()` for status pages, and its only query is
`StatusPages.IgnoreQueryFilters().Where(p => p.IsPublished && p.Slug == slug)`, projected to id, organization and version.
Everything after that runs inside the page's organization (`ICurrentTenant.EnterAsSystem(organizationId)`), with all filters on.
Architecture tests allow this file in the lists for `IgnoreQueryFilters` and `EnterAsSystem`, and check that the bypass occurs exactly
once and has exactly this condition.

**A read model of public fields only.** `PublicStatusPageDto` contains title, description, noindex, the overall state, the time it was
generated, and for each chosen monitor its public name, state, 90-day uptime and daily bars; for incidents only the public monitor
name, start, end, duration and whether it is ongoing. Monitors come from `status_page_monitors` joined with `monitors`, so only chosen
monitors appear, ordered by their position. No id of any row is in the answer.

**States.** Operational, degraded (the open incident is "too slow"), down (any other open incident), and unknown (paused, or never
checked). The page shows the worst; unknown counts only when every monitor is unknown.

**Unknown and unpublished are the same.** Both are `404` with the code `status_page_not_found`, the same body apart from trace ids,
the same headers and `no-store`. Nothing in the answer tells whether a slug exists.

**Slugs** are 3 to 50 lower-case letters, digits and single hyphens, unique across all organizations, and some are reserved
(`api`, `admin`, `status`, `login` and others that a page could be confused with).

## Alternatives

- **A denormalised table** written on every change and incident. Faster to read, but one more thing to keep in sync, and the cache
  (ADR 0016) already makes reads rare.
- **A database role or a view without tenant filters.** Hides the bypass in the database, where the architecture tests cannot see
  it.
- **The organization in the public URL** (`/public/{org}/status/{slug}`). Avoids the lookup, but exposes organization slugs and
  makes URLs longer.

## Consequences

- Row-level security (phase 7) will need the same narrow exception: a policy that allows reading published pages by slug.
- Leak tests prove the rules against a real database: unpublished pages, deleted pages, unchosen monitors, and monitors and incidents
  of another organization (also a row smuggled into `status_page_monitors` with SQL) never appear; the response has only whitelisted
  property names and no GUIDs, URLs or causes. Mutation checks: joining monitors without the filter, dropping `IsPublished`, a
  different answer for unpublished pages, and an id in the response are all caught.
