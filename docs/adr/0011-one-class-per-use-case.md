# ADR 0011: One class per use case, no mediator

- Status: Accepted
- Date: 2026-11-29

## Context

After phase 1b, `OrganizationService` held 14 operations and `AuthService` 9, behind interfaces with up to 17 members.
Every new feature touched the same two classes, and a test of one use case had to provide the dependencies of all.

## Decision

Every use case is one sealed class in `Pingra.Application` with one public method, `ExecuteAsync` (`Execute` when there
is nothing to await). Its constructor lists exactly what it needs. Endpoints receive the class from dependency injection
and call it directly.

- Use cases do not call each other and have no base class. What several of them need is a small collaborator with a
  name of its own: `OrganizationMutation` (lock, then check the role under the lock), `AuditTrail`, `SessionIssuer`,
  `OneTimeTokenRedeemer`, `PasswordRules`.
- Persistence is seen through role interfaces (`IOrganizations`, `IOrganizationQueries`, `IInvitations`, ...).
  Infrastructure may implement several of them in one class.
- Rules stay in the domain. A use case loads, asks the domain, saves, and triggers side effects after the commit.

There is **no mediator**. A request object, a handler interface and a dispatcher would add three types per use case, hide
the call from "go to definition", and move missing handlers from compile time to run time. Pipeline behaviours, the usual
reason for a mediator, are already covered: authorization and CSRF by endpoint policies and filters, errors by the
exception handler, logging by the request middleware, and transactions are explicit because their boundaries differ.

## Consequences

- A change to one use case touches one file, and its dependencies are visible in the constructor.
- 28 registrations in `AddPingraApplication`, listed one by one. A forgotten one fails the first test of its endpoint.
- Guardrail tests keep the shape: sealed, one public method, no base class, no calls between use cases, no interface
  with more than 8 members.
- If a cross-cutting need appears that endpoints and filters cannot cover, this decision is revisited.
