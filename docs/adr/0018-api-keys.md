# ADR 0018: API keys

- Status: Accepted
- Date: 2026-12-06

## Context

Programs (CI pipelines, deploy scripts, dashboards) need to manage monitors and read results without a person signing in. They
cannot use the access token of a person: it expires after minutes, it carries every right of that person, and it ends when the
person leaves. A key must act for the organization, with narrow rights, and it must be possible to stop it at once.

## Decision

**Format.** `pgr_<id>_<secret>`: `pgr_` as in the specification (section 6.8), 8 random bytes of id and 32 random bytes of secret,
both as lower-case hex (85 characters in all). The bytes come from `RandomNumberGenerator` through `IRandomBytes`. The suggested
`pk_live_` style was not taken: Pingra has no live/test split, and the secret check and log scrubbing already knew `pgr_`. The id
part, `pgr_<id>` (20 characters), is the **prefix**: it is not secret, is shown in lists, and has a unique index.

**Storage.** Only the prefix and `SHA-256(whole key)` are stored. The whole key is in one answer (`201` of `POST /api-keys`) and
never again; `ApiKeyToken.ToString()` prints `pgr_<id>_***`.

**Why a fast hash is enough.** Password hashes (bcrypt, scrypt, Argon2, PBKDF2) are slow because passwords have little entropy:
the slowness makes guessing a leaked hash expensive. A key has 256 random bits; guessing it from its hash takes about 2^255 tries
with any hash, slow or fast, so a slow hash adds no protection. It would cost tens of milliseconds of CPU on every request, which
turns every API call into a denial-of-service lever. A salt is not needed either: every secret is unique and random, so there
is nothing to precompute.

**Lookup and comparison.** The prefix finds the row (`ApiKeyDirectory`, the only cross-tenant read for keys, pinned by an
architecture test); the hash of the presented key is compared with `CryptographicOperations.FixedTimeEquals`. Timing can reveal
at most whether a prefix exists, and prefixes are not secret. The secret is checked before anything else: a wrong secret learns
nothing about the state of the key and is not audited (anybody can send one).

**Scopes.** `monitors:read`, `monitors:write`, `results:read`, `incidents:read`. They do not include each other.

**Authentication.** A selector scheme sends a request that carries `X-Api-Key` or `Authorization: Bearer pgr_…` to the key scheme,
everything else to JWT, so a request never has the rights of both. The key scheme first checks that the endpoint accepts keys
(`.AcceptApiKey(scope)` metadata); otherwise `401 api_key_not_accepted` without a database read. Then it verifies the key, enters
the key's organization as the tenant (after the secret matched, checked by an architecture test), and builds a principal with the
key id, organization, scopes and the plan's request limit. All tenant query filters work unchanged.

**Authorization.** The organization handler has a key branch: the route's organization must be the key's (else the same `404` as
for a non-member), the endpoint must accept keys and the key must have its scope (else `403 insufficient_scope`), and a change
needs a scope that allows the action (`ApiKeyPermissions`: only `ManageMonitors`, with `monitors:write`). Use cases that only
members may run take the member overload of `OrganizationMutation`, which refuses keys outright, so a mistake in the allow-list
still cannot reach them. The allow-list itself is in docs/role-matrix.md and pinned by an architecture test.

**Revocation and expiry.** Every request reads the key row; nothing is cached, so a revoked key is refused with the next request.
An expired key is refused from its expiry on. Both give the same `401 invalid_api_key` as an unknown key.

**Last use** is written at most every five minutes (`ApiKey.LastUseResolution`), not on every request.

**Audit.** `api_key.created`, `api_key.revoked`, and `api_key.rejected` with `revoked` or `expired`, at most once per key and five
minutes, so a script in a loop cannot flood the log. Audit entries name a user or an API key (`audit_log.api_key_id`), and a check
constraint requires exactly one. Changes made with a key are recorded with the key as actor.

**Ownership.** A key belongs to the organization. It keeps working when the member who created it leaves; Owners and Admins see
and revoke all keys. Revoked keys do not count against `max_api_keys`.

**Never logged.** `SecretScrubber` (both hosts) replaces anything shaped like a key with `pgr_<id>_[redacted]` and access tokens
with `[redacted-jwt]` in every log event property; `scripts/check-secrets.sh` already rejected the format in commits (rule
`pingra-api-key`), which this phase relied on while writing tests: test keys are assembled from parts.

## Alternatives

- **Signed, self-contained keys (JWT-like).** No database read, but no immediate revocation without a deny list, which brings the
  read back.
- **Caching verified keys for a minute.** Saves a read, but a revoked key would keep working for that minute.
- **Keys per user that act with the user's role.** Simpler to explain, but a key would change rights with every role change and
  die with the membership; programs need stable, narrow rights.
- **A password hash (Argon2) for the secret.** See above: no gain for 256-bit secrets, real cost per request.

## Consequences

- A request with a key costs one indexed read by prefix and one read of the plan limit; last use writes once per five minutes.
- Leak tests: a key of another organization against every tenant endpoint (discovered from routing) gets `404` or `401` exactly
  like for a missing organization and changes nothing; foreign ids through the own organization are not found; scopes are tested
  per endpoint; endpoints outside the allow-list refuse even a key with every scope.
