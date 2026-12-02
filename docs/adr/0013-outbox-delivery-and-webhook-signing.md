# ADR 0013: Outbox delivery semantics and webhook signing

- Status: Accepted
- Date: 2026-12-01

## Context

ADR 0004 decided that alerts are written to an outbox together with the incident. This one decides how they leave it: what a receiver can
rely on, what happens when something dies in between, and how a receiver knows that a message is from Pingra.

## Decision

**Claiming.** Every Worker runs an `AlertDispatcher`. It claims due rows (`Pending` or `Failed`, `next_attempt_at` reached, no lease) with
`FOR UPDATE SKIP LOCKED`, at most as many as it can start at once, and sets a lease of `SendTimeout` + `LeaseMargin` (20 s + 30 s). The
time is a parameter (ADR 0003). The statement returns ids and the end of the lease, no content.

**Sending.** Outside any transaction. `SendAlert` reads the delivery again in its tenant, checks that the lease is still its own, finds the
recipient of this moment, and asks the sender of that type of channel (`AlertSenders`, a map). A sender reports every failure as a result
with a code and throws only when it is cancelled. Codes are the only text that is stored or logged: `SendResult` refuses anything else.

**Completing.** One transaction under the row lock: `Sent`, or `Failed` with one attempt more and the next time, or `Dead`. The claim
(worker and end of the lease) must be the one that was taken, so a worker that comes back late changes nothing. A lease that ended
still counts until the next claim of any worker has recorded it as a crash.

**At least once.** When a Worker dies between sending and completing, or the transaction fails, the lease ends and the message is sent
again, with the same delivery id and the same payload. Exactly once is impossible without the help of the receiver, and the id is that
help. During a shutdown running attempts may finish (`ShutdownGracePeriod`), what was sent is recorded even after that, and the leases
of the rest are released.

**Retries.** 30 s, 2 min, 10 min, 1 h, 6 h, then `Dead`: six attempts in a little over seven hours (`Alerts:RetryDelays`). A fault of Pingra is a
failed attempt, so it ends, too.

**Interrupted attempts count.** A lease that ended without a completion means that a worker died. The next claim records it like a
failed attempt (`interrupted`): one attempt more, and the next one after the pause of the schedule, or `Dead` when none is left. So six
crashes take as long as six failures, and a delivery that kills its worker cannot go on forever. A lease that was released at a shutdown
does not count. The rule is the one of the aggregate, written in SQL because it has to cover all tenants in one statement.

**What can change is tried again**: 5xx, 401 and 403 (a configuration of the receiver, for example during a rotation), 408, 425, 429, timeouts and connection errors, also DNS and TLS. A 3xx, every other 4xx, a
blocked target, a malformed URL and settings that cannot be decrypted are `Dead` after this attempt. `Retry-After` replaces the pause of the schedule when it is longer, up to
one hour.

**Final without an attempt** (`Dead`): the channel was disabled (`channel_disabled`) or deleted (`channel_deleted`), or the address does not belong to a
confirmed member of the organization any more (`recipient_not_a_member`). Messages about unreadable secrets need somebody who is still
Owner or Admin. Deliveries survive the deletion of their channel (`channel_id` becomes null), otherwise the history of an incident would
change. Deleting a channel ends what waits for it in the same transaction; what is being sent at that moment is left to the dispatcher.
Test messages belong to nothing but their channel and are deleted with it: a check constraint demands that every delivery has an
organization and a channel, a person or an incident, and not both a channel and a person. Deleting the organization deletes all of them.

**Webhooks.** `POST` with the guarded client of the checks (`GuardedHttp`): the same address and port policy, TLS validation, no proxy.
Redirects are not followed: a 3xx is final (`redirect_not_followed`). Following them would let the receiver, or an open redirect on its host, choose
another target for a signed message. The answer counts when its headers are there, and its body is never read. Only 2xx is success.

**Signature.** `X-Pingra-Signature: t=<unix seconds>,v1=<hex HMAC-SHA256(secret, t + "." + raw body)>`. The time is signed, so a receiver can
refuse old messages. The name `v1` leaves room for another algorithm next to it. Every attempt is signed anew, because a retry after
six hours would otherwise be refused as a replay. HMAC instead of a public key: one shared secret for each channel, nothing to distribute.

**Encryption of the target.** The URL of a webhook often contains a token. It is stored encrypted (ADR 0010) next to its scheme and host, which
the API shows (`https://hooks.example.com/…`). Only `WebhookAlertSender` decrypts it, when it sends. It also applies the rules of the URL
again, because what is open for the demo can change. Nobody can read a URL back, so an empty target in an update means "keep it".

## Consequences

- Receivers must deduplicate by delivery id and tolerate messages out of order. [docs/webhooks.md](../webhooks.md) says how.
- A message can arrive again when a Worker stops hard at the wrong moment, also by email. An email has no deduplication.
- **One slow tenant can use the slots of others** (10 per Worker, 10 s each). There is no fairness between organizations yet.
- Rotating the secret is immediate. There is no period with two valid secrets. A receiver that answers 401 or 403 until it has the new
  one gets the message again later, because these answers are tried again.
- Losing an encryption key makes the messages of webhooks `Dead` at once (`secret_unreadable`), until the URL is entered again.
- Existing rows: the migration cannot encrypt, because keys are in the configuration of the hosts. No release could create channels before
  it, so there is nothing to encrypt. A check constraint (a webhook has a ciphertext) stops the migration if there is something
  anyway, instead of leaving a readable URL behind.

## Alternatives

- **Encrypting old rows at first use.** It would need a state "not yet encrypted" that every reader has to know, for rows that do not exist.
- **A message broker.** It would not remove the outbox, and at least once stays (ADR 0004).
- **Marking a delivery as sent before sending it** (at most once). A lost alert is worse than a repeated one.
- **Reading the webhook answer** to show it to the customer. It would turn the Worker into a way to read other servers (docs/ssrf.md).
