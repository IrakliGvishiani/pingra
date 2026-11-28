# ADR 0001: Monorepo

- Status: Accepted
- Date: 2026-11-28

## Context

Pingra consists of a .NET API, a .NET worker, a demo target, an Angular web client, Docker assets and
documentation. Many changes cut across these parts: a new API endpoint usually needs a web screen, a test and
documentation in the same change. The project is built and maintained by a very small team.

## Decision

Keep everything in one repository: `src/` (.NET projects), `tests/`, `web/` (Angular), `docker/`, `docs/`,
one `docker-compose.yml` and one CI workflow.

## Consequences

- Atomic changes across API, worker and web in a single commit and pull request.
- One CI pipeline, one README and one place for ADRs; versions of the parts can never drift apart.
- CI runs everything on every change. This is acceptable at this size; path filters can be added later if
  builds become slow.
- Tooling for two ecosystems (dotnet and npm) lives side by side and must be documented clearly.
