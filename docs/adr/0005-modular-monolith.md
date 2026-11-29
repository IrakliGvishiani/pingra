# ADR 0005: Modular monolith, not microservices

- Status: Accepted
- Date: 2026-11-28

## Context

Pingra has several functional areas (accounts and organizations, monitors, check engine, incidents and
alerts, analytics, status pages, API keys). They share data and often must change state together in one
transaction (for example check result, incident and outbox rows). The team is very small. The same trade-off
was made in an earlier project (FinCore).

## Decision

Build a modular monolith with Clean Architecture layers:

- `Pingra.Domain`: entities and rules, no dependencies.
- `Pingra.Application`: one class per use case (ADR 0011) and their interfaces, depends on Domain.
- `Pingra.Infrastructure`: EF Core/Npgsql, Redis, HTTP, email, depends on Application.
- Two hosts on the same code base: `Pingra.Api` and `Pingra.Worker`, each depending on Application and
  Infrastructure. They scale independently but share one database.
- `Pingra.DemoTarget` stands alone and is not part of the product.

Functional areas are kept apart by folders and namespaces inside the layers. Architecture tests guard the
dependency rule.

## Consequences

- One transaction boundary and one deployment unit per host; no distributed transactions or network calls
  between services.
- Simple local development and testing.
- Worker and API still scale independently, which covers the main scaling need (checks).
- Module boundaries are enforced by convention and tests, not by the network. Extracting a service later is
  possible but not planned.
