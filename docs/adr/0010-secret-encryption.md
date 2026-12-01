# ADR 0010: Single-layer AES-256-GCM encryption with versioned keys for stored secrets

- Status: Accepted
- Date: 2026-11-29

## Context

Monitors store header values such as API tokens of the monitored service. They must be encrypted at rest, never returned
by the API, and be readable by two processes: the API encrypts, the Worker decrypts when it runs a check (phase 3).

ASP.NET Core Data Protection was considered. It would need a key ring that API and Worker share, so a storage location,
its own protection and its own backup. Its keys expire and rotate automatically, which is useful for cookies and
awkward for data that must stay readable for years.

## Decision

- `ISecretProtector` (Application) has two operations, `Protect` and `Unprotect`. `AesGcmSecretProtector`
  (Infrastructure) implements it with AES-256-GCM and a random 96-bit nonce for every encryption.
- Format: `v1:<keyId>:<base64 of nonce, ciphertext and 128-bit tag>`. The prefix `v1:<keyId>` is authenticated, too.
- Keys come from configuration: `Secrets:Encryption:ActiveKeyId` and `Secrets:Encryption:Keys:<id>` (base64, 32 bytes).
  New values use the active key. Every listed key can decrypt.
- API and Worker refuse to start when a key is missing or is not 32 bytes, and outside Development also when it is the
  placeholder that is committed for local use.
- Since phase 4 the URL and the signing secret of webhook channels are stored the same way (ADR 0013).
- The domain holds a `ProtectedValue`, never plain text. Responses contain no value for a secret header, and there is
  no endpoint that reveals one.

This is a single layer: every value is encrypted directly with a key from the configuration. It is not envelope
encryption, there is no data key per record. With a key that comes from configuration, a second layer would protect
nothing more.

## Secrets belong to an origin

Whoever may edit a monitor could otherwise point it to a server of their own, keep the header, and receive the secret
with the next check. Therefore, when an update changes the origin of the URL (scheme, host or port, compared after
normalization, so the case of the host and default ports do not count):

- No stored value is kept. A secret header that is sent without a value, or a request without `headers` while secrets are
  stored, is answered with 400 and `secret_header_value_required` for each of these headers. Nothing is changed.
- A `headers` list that leaves a secret header out deletes it. That is allowed, because the secret is never sent again.
- A change of the path or the query keeps stored secrets.

The use case reports the errors. Independent of it, `Monitor.ChangeTarget` drops the secrets when the origin changes, so a
later caller that forgets the rule loses a value instead of leaking it.

## Key rotation

1. Add the new key under a new id, next to the old one, and deploy API and Worker.
2. Set `ActiveKeyId` to the new id and deploy again. (In one step, a process that still runs with the old configuration
   could not read what the other one already writes.)
3. Old values stay readable. They are rewritten only when somebody enters a new value.
4. Remove the old key only when no row uses it:
   `SELECT count(*) FROM monitors WHERE headers::text LIKE '%v1:<old id>:%'` and
   `SELECT count(*) FROM alert_channels WHERE target_ciphertext LIKE 'v1:<old id>:%' OR signing_secret LIKE 'v1:<old id>:%'`.

There is no job that re-encrypts all rows. It is needed before an old key can be retired on a schedule.

## Consequences

- **Key loss** makes every stored secret unreadable for good. Keys have to be backed up separately from the database.
  Monitors with secrets then stop being checked (`ConfigurationError`) and keep their last state.
- **No HSM or KMS.** Keys are in the memory and the configuration of both processes. Whoever controls one of them, or
  can read its environment, can decrypt everything. The encryption protects database files, dumps and backups.
- **Not bound to the row.** A ciphertext does not name its monitor or header, so somebody with write access to the
  database could move it to another monitor. Binding needs the ids at encryption time and would be a `v2`.
- **Nonces are random.** With one key this is safe up to about 2^32 encryptions, far beyond what is expected.
- **The length is visible.** A ciphertext is as long as its plain text.
- **Redirects.** Checks drop secret headers when a server redirects to another origin (ADR 0012), so an open redirect on the
  monitored server does not leak them.
- The body of a monitor and plain headers are not encrypted. The web client says which headers are secret.

## Known future improvements

- True envelope encryption with per-record data keys and a KMS, as format `v2`.
- Planned for phase 7: binding a ciphertext to its monitor and header (associated data of AES-GCM).
- A job that re-encrypts all rows after a rotation.
