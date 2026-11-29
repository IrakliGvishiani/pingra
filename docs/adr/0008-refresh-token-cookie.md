# ADR 0008: Rotating refresh token in an HttpOnly cookie

- Status: Accepted
- Date: 2026-11-29

## Context

FinCore kept its refresh token where JavaScript could read it, so one XSS bug could steal a long-lived session. The
Pingra web client and API share one origin through a proxy, so a cookie can be strictly first-party.

## Decision

**Access token.** JWT (HS256), 15 minutes, returned only in the JSON body and held in memory by the client. Claims are
`sub`, `email` and `platform_admin` plus the registered `iss`, `aud`, `iat`, `nbf`, `exp`. Organization roles are never
in the token.

**Refresh token.** 256 random bits; only the SHA-256 hash is stored. It travels only in the cookie `pingra_rt`
(HttpOnly, Secure, SameSite=Strict, path `/api/v1/auth`, 14 days). A family ends `Auth:RefreshAbsoluteLifetimeDays`
(default 30) after the login, however often it rotates. The limit is checked against the start of the family, so lowering
the setting applies to existing sessions.

**Rotation and reuse.** Every use replaces the token. Presenting a used token revokes its family (the chain that
started at one login). The pure decision is `RefreshToken.Evaluate`. Refresh, login, logout, reset and logout-all lock
the user row first, so they run one after the other for a user and cannot leave a live token behind.

**Tabs.** Two tabs can refresh with the same cookie at the same moment. For 10 seconds after its first use, the
immediately previous token (none of its successors was used yet) yields another token of the family. The window is
counted from the first use and does not extend itself.

**Fork detection.** A grace refresh creates two branches, and the browser keeps one. If a token is presented while a
sibling branch was used more than 10 seconds earlier, two parties hold tokens: the family is revoked.

**CSRF.** SameSite=Strict is the main defense. In addition refresh and logout require `X-Pingra-Client: web` and a
JSON content type, which a cross-site page cannot send without a CORS preflight. The API enables no CORS.

**Email links.** Confirmation (24 hours) and reset (1 hour) tokens are random, single-use and stored as hashes, so no
Data Protection key ring has to be shared or persisted. A reset or logout-all revokes all families.

**Not revealing accounts.** Register, resend and forgot-password answer generically and look the account up after the
response. Unknown address, wrong password and locked account give the same login answer and all verify a hash.

## Consequences and residual risks

- XSS can still act as the user while the page is open; it cannot take the refresh token away.
- An access token stays valid for up to 15 minutes (plus 30 seconds clock skew) after logout, reset or removal of the
  platform-admin flag. Organization roles and membership are checked on every request and change at once.
- A token stolen and used within the grace window yields a working session until both branches are in use, or until
  logout. If the victim never refreshes again, the theft is not noticed.
- A response that is lost after the server rotated can be retried for 10 seconds; later it counts as reuse and the user
  has to sign in again.
- Anyone who knows an address can lock its account for 15 minutes at a time. Existing sessions and the password reset
  keep working. There is no rate limiting before phase 6, so emails can also be requested in bulk.
- Registering an address that is still unconfirmed replaces its password and name, and the earlier links stop working at
  once, so a link only ever activates the password it was sent for. Whoever registers last wins: if a stranger does, and
  the owner then confirms the newest email, the password of the stranger is active until the owner resets it.
- Unconfirmed accounts are kept forever for now. The maintenance loop will purge them after 7 days (phase 5).
- Creating an account costs a few milliseconds more than finding a taken address, after equal hashing work. This was
  not measured statistically.
- The email queue is in memory: jobs queued during a crash are lost and have to be requested again. Auth emails move to
  the outbox in phase 4.
- The invitation preview takes the token in the query string. It is not logged by the API, but a proxy in front of it
  may log URLs and must be configured not to.
- `Secure` on plain http works on `localhost` in Chromium and Firefox. Safari does not store such cookies.
- The stored IP is the direct peer. Forwarded headers must be configured when a proxy is added, otherwise it records
  the proxy.
