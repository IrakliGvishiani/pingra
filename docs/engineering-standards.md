# Engineering standards

Object-oriented design and SOLID are used where they make code simpler to change and to test. A layer, interface or
pattern needs a reason: a second implementation, a test seam or an architectural boundary. The decision is recorded in
[ADR 0009](adr/0009-engineering-standards.md). Examples marked *planned* do not exist yet. Older code does not follow
every rule; each phase report lists known violations.

## Encapsulation and a rich domain model

Entities and value objects protect their invariants through constructors or factory methods and behaviour methods.
There are no public setters on state that has rules. A primitive that carries rules becomes a small, immutable, tested
value object. Domain exceptions carry stable codes.

- `Organization` owns its members: `ChangeRole`, `RemoveMember` and `TransferOwnership` keep the last-owner rule.
- `RefreshToken.Evaluate` decides between rotation, grace, reuse and fork. The service only carries the decision out.
- *Planned:* `MonitorUrl` and `CheckInterval` as value objects.

## Single responsibility

One reason to change per class; a handler or service implements one use case. No "Manager", "Helper" or "Util" classes.
Orchestration, business rules and I/O are separate.

- `OrganizationPermissions` holds the role matrix and nothing else; authorization handlers and use cases both ask it.
- `EmailTemplates` writes messages, `SmtpEmailSender` delivers them, `EmailQueueService` runs the queue.
- `RefreshCookie` is the only class that knows the cookie's name, path and flags.

## Open/closed

Variants are added as classes, not by editing switch statements. A plain switch is fine for a small closed set.

- `OrganizationRequirement` takes the action, so a new tenant policy needs no new authorization handler.
- *Planned:* one alert sender per channel type, resolved by key; check assertions (status, response time, body) as
  separate rule objects; rate-limit policies.
- Deliberately a switch: `ErrorKind` to HTTP status, and the roles in `OrganizationPermissions`. Both sets are closed.

## Liskov substitution

Every implementation honours the contract of its abstraction, including nullability, exceptions and cancellation.
Several implementations (a real one and a fake) share contract tests.

- `HttpCurrentUser` and `AnonymousUser` both express "no caller" as null and never throw.
- `ShiftedTimeProvider` (tests) only moves the clock forward and keeps the behaviour of `TimeProvider`.
- *Planned:* contract tests shared by `SmtpEmailSender` and `FakeEmailSender`, and by all alert senders.

## Interface segregation

Interfaces are small and role-specific. Consumers depend only on what they use.

- `IEmailSender` (deliver) and `IEmailQueue` (enqueue) are separate: use cases cannot send synchronously.
- `ICurrentUser` (who calls) and `ICurrentTenant` (where) are separate.
- `IAccessTokenIssuer` has one method and says nothing about refresh tokens.

## Dependency inversion

Domain and Application depend on abstractions they own, and Infrastructure implements them. Only the hosts compose.
Time comes from `TimeProvider`. There is no static access to clock, random values, HTTP or database inside Domain or
Application logic, and no service locator.

- `IUserAccounts` belongs to Application, so ASP.NET Core Identity stays inside Infrastructure.
- `ITokenGenerator` supplies random tokens; domain factories receive the hash and the current time as arguments.
- Architecture tests fail when Domain references a package or Application references Infrastructure or a host.

## Composition, records, sealed classes

Composition comes before inheritance. Classes are sealed by default. Immutable DTOs and value objects are records.

- `HeartbeatLoopService` is the one abstract base class: the three worker loops are real variants of it.
- `OrganizationDto`, `PagedResult<T>` and `EmailMessage` are records.

## Tests

Tests check behaviour, not implementation details, and prefer small fakes to heavy mocking.

- Account tests drive the HTTP API on real PostgreSQL; only email and time are replaced, by `FakeEmailSender` and
  `ShiftedTimeProvider`. No mocking library is used.
- Critical rules are mutation-checked: break the rule on purpose, and a test must fail.

## Web client

Small focused services and components; injection tokens at the boundaries (HTTP wrapper, storage, clock, Web Locks,
BroadcastChannel); container and presentational components kept apart; no business logic in templates.

- `AuthService` knows no router and no toast; `SessionEndHandler` turns the end of a session into one message and one
  navigation.
- `MemberList` only shows members and emits intents; `MembersPage` loads, confirms and calls the API.
- `CLOCK`, `WEB_LOCKS`, `BROADCAST_CHANNEL`, the storages and `API_CLIENT` are injection tokens. Tests fake several tabs
  with them, and a source check forbids going around them.

## Deliberately not done

| Not done | Reason |
|---|---|
| An interface for every class | `AuthService` has one implementation and is tested through the API. An interface would only be a second place to edit. |
| A generic repository around EF Core | `DbContext` already is one. Stores expose the few queries the use cases need, for example "lock, then load". |
| Mediator-style indirection | Endpoints call the use case directly. A dispatcher would hide that without giving anything back. |
| Deep inheritance hierarchies | They couple variants to a shared base. One abstract base class is enough so far. |
| Abstractions "for the future" | The second case usually has a different shape than expected. They are added when it exists. |
| A mocking library | Small fakes are readable and behave like the real thing. |
