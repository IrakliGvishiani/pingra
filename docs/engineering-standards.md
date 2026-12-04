# Engineering standards

Object-oriented design and SOLID are used where they make code simpler to change and to test. A layer, interface or
pattern needs a reason: a second implementation, a test seam or an architectural boundary. The decision is recorded in
[ADR 0009](adr/0009-engineering-standards.md). Examples marked *planned* do not exist yet. Guardrail tests
check what a machine can check; the known violations are listed at the end.

## Encapsulation and a rich domain model

Entities and value objects protect their invariants through constructors or factory methods and behaviour methods.
There are no public setters on state that has rules. A primitive that carries rules becomes a small, immutable, tested
value object. Domain exceptions carry stable codes.

- `Organization` owns its members: `ChangeRole`, `RemoveMember` and `TransferOwnership` keep the last-owner rule.
- `RefreshToken.Evaluate` decides between rotation, grace, reuse and fork. The service only carries the decision out.
- `EmailAddress` and `OrganizationSlug` are value objects: an invalid one cannot exist, and the email normalization rule
  has one home. `Plan` can only be created with valid limits.
- `Monitor` changes through `ChangeTarget`, `ChangeSchedule` and the like, which take validated value objects (`MonitorUrl`,
  `CheckInterval`, `ExpectedStatus`, `MonitorHeader`). It holds secrets as `ProtectedValue`, so plain text cannot get in.

## Single responsibility

One reason to change per class; a handler or service implements one use case. No "Manager", "Helper" or "Util" classes.
Orchestration, business rules and I/O are separate.

- `OrganizationPermissions` holds the role matrix and nothing else; authorization handlers and use cases both ask it.
- `EmailTemplates` writes messages, `SmtpEmailSender` delivers them, `EmailQueueService` runs the queue.
- Every use case is one sealed class with one method ([ADR 0011](adr/0011-one-class-per-use-case.md)): `SignIn`,
  `InviteMember`, `TransferOwnership`.
- `CredentialCheck` is the only place that decides about a password and the lockout.
- `RefreshCookie` is the only class that knows the cookie's name, path and flags.

## Open/closed

Variants are added as classes, not by editing switch statements. A plain switch is fine for a small closed set.

- `OrganizationRequirement` takes the action, so a new tenant policy needs no new authorization handler.
- `ICheckRule`: every expectation of a check is a class of its own (`ExpectedStatusRule`, `MaxResponseTimeRule`, `BodyContainsRule`). A new
  one is a new class and a registration.
- `IAlertSender`: one class per type of channel, found through `AlertSenders` (a map). A new type is a new class and a registration, the
  dispatcher does not change.
- *Planned:* rate-limit policies.
- Deliberately a switch: `ErrorKind` to HTTP status, and the roles in `OrganizationPermissions`. Both sets are closed.

## Liskov substitution

Every implementation honours the contract of its abstraction, including nullability, exceptions and cancellation.
Several implementations (a real one and a fake) share contract tests.

- `HttpCurrentUser` and `AnonymousUser` both express "no caller" as null and never throw.
- `ShiftedTimeProvider` (tests) only moves the clock forward and keeps the behaviour of `TimeProvider`.
- `EmailSenderContract` runs against `FakeEmailSender` and against `SmtpEmailSender` with a real Mailpit. It found that the
  fake ignored cancellation. Clock, caller and email queue have contracts, too.
- `DnsResolverContract` and `EndpointConnectorContract` run against the real classes and the fakes the SSRF tests rely on.
- `AlertSenderContract` (success, failure, cancellation) runs against the fake, the webhook sender, the email sender, and the email sender
  with a real Mailpit.

## Interface segregation

Interfaces are small and role-specific. Consumers depend only on what they use.

- `IEmailSender` (deliver) and `IEmailQueue` (enqueue) are separate: use cases cannot send synchronously.
- `ICurrentUser` (who calls) and `ICurrentTenant` (where) are separate.
- `IOrganizations`, `IOrganizationQueries`, `IMemberQueries`, `IInvitations` and `IMembershipResolver` replace one store
  interface with 17 members. The authorization handler depends on the single method it needs.

## Dependency inversion

Domain and Application depend on abstractions they own, and Infrastructure implements them. Only the hosts compose.
Time comes from `TimeProvider`. There is no static access to clock, random values, HTTP or database inside Domain or
Application logic, and no service locator.

- `IAccountReader` and `IPasswordVerifier` belong to Application, so ASP.NET Core Identity stays inside Infrastructure.
- `ITokenGenerator` supplies random tokens; domain factories receive the hash and the current time as arguments.
- Exempt: `Guid.CreateVersion7(now)` in Domain, for ids only. No rule depends on the value of an id.
- Architecture tests fail when Domain references a package or Application references Infrastructure or a host.
- `LeaseStore` is raw SQL on purpose (SKIP LOCKED across tenants). It is on the allow-list of the architecture test, which also names who
  may act in a tenant without a user (`MonitorCheckJob`). No class ignores the query filters.

## Composition, records, sealed classes

Composition comes before inheritance. Classes are sealed by default. Immutable DTOs and value objects are records.

- `IntervalLoopService` is the one abstract base class: the two interval loops (rollups, retention) are real variants of it.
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
- `UptimeBars` only draws 90 days and shows the hovered one; `PublicStatusPage` loads and decides the texts. The public page
  uses its own small `PublicStatusApi` and needs nothing of the session.
- `CLOCK`, `WEB_LOCKS`, `BROADCAST_CHANNEL`, the storages and `API_CLIENT` are injection tokens. Tests fake several tabs
  with them, and a source check forbids going around them.

## Deliberately not done

| Not done | Reason |
|---|---|
| An interface for every class | `SignIn` has one implementation and is tested through the API. An interface would only be a second place to edit. |
| A generic repository around EF Core | `DbContext` already is one. Stores expose the few queries the use cases need, for example "lock, then load". |
| Mediator-style indirection | Endpoints call the use case directly. A dispatcher would hide that without giving anything back (ADR 0011). |
| Deep inheritance hierarchies | They couple variants to a shared base. One abstract base class is enough so far. |
| Abstractions "for the future" | The second case usually has a different shape than expected. They are added when it exists. |
| A mocking library | Small fakes are readable and behave like the real thing. |

## Known violations

| Where | What | Plan |
|---|---|---|
| `EmailJobHandler` | Handles three kinds of jobs and sends them. | One handler per job when auth emails move to the outbox (not planned yet). |
| `PingraDbContext` | Defines the model and enforces tenants on save. | Move the enforcement to an interceptor together with row-level security (phase 7). |
| `UserAccounts` | Implements five role interfaces. | Acceptable while each is small. Split when one of them grows. |
| `OrganizationInvitation.Create`, `Organization.Create` | Take raw strings and parse them, so that all field errors are reported together. | Keep. Parsing in the endpoint would spread the error collection. |
| `SettingsPage` (web) | Rename, transfer and delete in one component. | Split when a later phase adds settings. Monitors did not. |
| `InviteForm` (web) | Calls the API itself, so it is not purely presentational. | Keep until a second place invites people. |
| Web boundaries | The fakes for clock, locks, channel, storage, visibility and chart share no contract tests with the browser implementations. | Together with the next change of these boundaries. |
| `UpdateMonitor` | Reads, checks and applies up to twelve optional properties in one class, and chooses between three ways to apply target and expectations. | Keep while there is one caller. Split by aggregate method when API keys get scopes per property (phase 6). |
| `MonitorSettings.cs` (Domain) | Several small value objects in one file, unlike the rest. | Split with the next change. |
| `MonitorStore` | Commands, queries and plans behind three role interfaces. | Same as `UserAccounts`. |
| `Monitor` | Settings, state machine and lease rules in one aggregate (over 300 lines). | They share invariants (a completion needs all three). Incidents became an aggregate of their own and added one field (the episode of unreadable secrets). Split when maintenance windows or similar add a rule. |
| `RetentionRun` (Worker) | Decides the cutoffs, walks the organizations and purges accounts. | Move the cutoffs into a policy class when a third kind of rule appears. |
| `ChannelsPage` (web) | Loads, opens dialogs, runs five actions and follows a test. | Move the actions to a class like `MonitorActions` when a second page needs them. |
| `RetireChannelAsync` | Writes the state `Dead` in SQL, past the aggregate. | Keep: it has to be one statement, or a dispatcher could claim a row in between. The claim that records crashed attempts by the schedule is the same case: the rule of `AlertDelivery.Complete`, written again in SQL. |
| `AlertChannelStore`, `AlertOutboxStore`, `ChannelSelectionStore` | Implement two role interfaces each. | Same as `UserAccounts`. |
| `IMonitorLock`, `IDeliveryLock` | Two interfaces of the same shape. | Keep: they lock different things, and a shared one would need a type parameter or a name. |
| `PublicStatusReader.cs` | Holds the reader, the cache and the options of public status pages. | One file keeps the single tenant bypass easy to audit (ADR 0017). Move the cache out when it moves to Redis. |
| `StatusPageSupport.cs` | Errors, input reader and presenter of status pages in one file. | Split with the next change, like `MonitorSettings.cs`. |
| `StatusPageEditor` (web) | Loads, holds the form and runs publish, unpublish and delete. | Move the actions out when a second place needs them. |
| `AlertRecipient` | Holds fields for both types of channel, each sender uses its own. | Give every type its own recipient when a third type of channel comes. |
