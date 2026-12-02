# Webhooks for receivers

A webhook channel posts a JSON message when a monitor goes down and when it is back up. This page is for whoever writes the receiver.
Decisions and reasons: [ADR 0013](adr/0013-outbox-delivery-and-webhook-signing.md).

## The request

`POST` to the URL of the channel, over https with a valid certificate. Redirects are not followed.

| Header | Value |
|---|---|
| `Content-Type` | `application/json` |
| `User-Agent` | `Pingra-Webhook/1.0` |
| `X-Pingra-Event` | `Opened`, `Resolved` or `Test` |
| `X-Pingra-Delivery` | The delivery id, the same in every repeat |
| `X-Pingra-Timestamp` | When this attempt was signed, in Unix seconds |
| `X-Pingra-Signature` | `t=<unix seconds>,v1=<signature>` |

Answer with any 2xx status within 10 seconds (until your headers arrive). The body of your answer is not read.

## The payload

| Property | Type | |
|---|---|---|
| `version` | number | 1. Properties may be added without a new version, so ignore what you do not know |
| `deliveryId` | string | The same as `X-Pingra-Delivery` |
| `event` | string | `Opened`, `Resolved` or `Test` |
| `createdAt` | string | When the event happened, not when it is sent |
| `incident` | object or null | Null in a test |
| `incident.id` | string | The same in `Opened` and `Resolved` |
| `incident.status` | string | `Open` or `Resolved`, at the time of the event |
| `incident.startedAt` | string | |
| `incident.resolvedAt` | string or null | |
| `incident.cause` | string | `Timeout`, `Dns`, `Connect`, `Tls`, `UnexpectedStatus`, `TooSlow`, `BodyMismatch`, `Blocked`, `TooManyRedirects` |
| `incident.lastStatusCode` | number or null | Null when no answer arrived |
| `incident.failedChecks` | number | 1 in `Opened` |
| `monitor` | object or null | `id`, `name` and `url`. Null in a test. The URL has no query string |
| `organization` | object | `id`, `name` and `slug` |

Times are in UTC. The order of the properties and the spaces between them are not fixed.

## Verify the signature

1. Take `t` and `v1` from `X-Pingra-Signature`.
2. Refuse the request when `t` differs from your clock by more than **5 minutes**. Without this step, somebody who recorded a request
   could send it again later.
3. Compute HMAC-SHA256 over `t`, a dot and the **raw body** (the bytes that arrived, before any JSON parser). The key is the secret as
   UTF-8 text, exactly as it was shown. The result is written in lower-case hex.
4. Compare it with `v1` in constant time. Only then read the JSON.

`X-Pingra-Timestamp` has the same value as `t`. Use `t`: it is the one that belongs to the signature.

C#:

```csharp
using System.Globalization;
using System.Security.Cryptography;
using System.Text;

public static class PingraWebhook
{
    public static bool IsValid(string secret, string signatureHeader, byte[] rawBody, DateTimeOffset now)
    {
        var parts = signatureHeader.Split(',').Select(p => p.Split('=', 2)).Where(p => p.Length == 2).ToArray();
        var time = parts.FirstOrDefault(p => p[0] == "t")?[1];
        var signature = parts.FirstOrDefault(p => p[0] == "v1")?[1];
        if (signature is null || !long.TryParse(time, NumberStyles.None, CultureInfo.InvariantCulture, out var seconds))
        {
            return false;
        }

        // Replay protection: an old message is refused, even if its signature is right.
        if (Math.Abs(now.ToUnixTimeSeconds() - seconds) > 300)
        {
            return false;
        }

        byte[] signed = [.. Encoding.UTF8.GetBytes($"{time}."), .. rawBody];
        var expected = Convert.ToHexStringLower(HMACSHA256.HashData(Encoding.UTF8.GetBytes(secret), signed));
        return CryptographicOperations.FixedTimeEquals(Encoding.UTF8.GetBytes(expected), Encoding.UTF8.GetBytes(signature));
    }
}
```

Node:

```js
import { createHmac, timingSafeEqual } from 'node:crypto';

export function isValid(secret, signatureHeader, rawBody, nowSeconds = Math.floor(Date.now() / 1000)) {
  const parts = Object.fromEntries(signatureHeader.split(',').map((part) => part.split('=', 2)));
  if (!/^\d+$/.test(parts.t ?? '') || !/^[0-9a-f]{64}$/.test(parts.v1 ?? '')) return false;

  // Replay protection: an old message is refused, even if its signature is right.
  if (Math.abs(nowSeconds - Number(parts.t)) > 300) return false;

  // rawBody is a Buffer. With Express: express.raw({ type: 'application/json' })
  const expected = createHmac('sha256', secret).update(`${parts.t}.`).update(rawBody).digest();
  return timingSafeEqual(expected, Buffer.from(parts.v1, 'hex'));
}
```

A test vector (more in `tests/shared/webhook-signatures.json`, both examples are tested with them). The body is one line without a line
break at its end:

| | |
|---|---|
| Secret | `change_me_webhook_secret_for_tests_only` |
| `t` | `1796126400` |
| Signature | `t=1796126400,v1=46599f5f23979eef3d34f77c1e90e5fde49a8165d15a9d68345f848b7b74b36d` |

```json
{"version":1,"deliveryId":"019aa000-0000-7000-8000-000000000001","event":"Opened","createdAt":"2026-12-01T12:00:00+00:00","incident":{"id":"019aa000-0000-7000-8000-000000000002","status":"Open","startedAt":"2026-12-01T12:00:00+00:00","resolvedAt":null,"cause":"UnexpectedStatus","lastStatusCode":503,"failedChecks":1},"monitor":{"id":"019aa000-0000-7000-8000-000000000003","name":"Payments","url":"https://example.com/health"},"organization":{"id":"019aa000-0000-7000-8000-000000000004","name":"Acme","slug":"acme"}}
```

## The secret

It is shown once, when the channel is created and when it is rotated. Rotating replaces it at once: messages that are still waiting are
signed with the new one. There is no period in which both are valid. Answer 401 or 403 while your receiver does not have the new secret yet:
the message is repeated by the schedule below, signed with the secret of that moment.

## Repeats, order and duplicates

- **At least once.** A message can arrive twice, for example when your answer was lost or when a worker stopped before it wrote down that
  the message was sent. Keep the delivery ids you have processed (a day is enough) and answer 2xx to a repeat without acting on it.
- **Every attempt has the same id and the same body.** Timestamp and signature are new.
- **No order.** When `Opened` has to be repeated, `Resolved` can arrive before it. `incident.status` and `createdAt` tell what is newer.
- **One message** for each event of an incident and channel. While an incident is open, further failed checks send nothing.

## Retries

After a failed attempt the next one follows after **30 seconds, 2 minutes, 10 minutes, 1 hour and 6 hours**. After 6 failed attempts the
message is dead and is not sent again. Every attempt goes to the URL and is signed with the secret that the channel has then. When the
channel is disabled or deleted, messages that are waiting are dropped.

- **Tried again:** 5xx, 401, 403, 408, 425, 429, timeouts, and connections that fail, also because of DNS or TLS.
- **Dead at once:** 3xx, every other 4xx (for example 404, 410), a target that is not allowed or not a URL, and settings of the
  channel that Pingra cannot decrypt.
- **`Retry-After`** (seconds or a date) with an answer that is tried again is kept when it is longer than the pause above, up to one hour.
- An attempt during which a worker of Pingra died counts as one, and the next one follows the same pauses. You may have received its
  message.

Reasons that Pingra stores for a failed attempt:

| Reason | Meaning |
|---|---|
| `status_<code>` | An answer outside 2xx and 3xx. Final for 4xx other than 401, 403, 408, 425 and 429 |
| `redirect_not_followed` | A 3xx answer. Final |
| `timeout` | No answer in time |
| `dns_failed` | The host name cannot be resolved |
| `connect_failed` | No connection, or the answer is not valid HTTP |
| `tls_failed` | The certificate or the protocol is not accepted |
| `blocked` | The address, the port or the scheme is not allowed ([ssrf.md](ssrf.md)). Final |
| `url_invalid` | The stored target is not a URL. Final |
| `interrupted` | A worker of Pingra died during the attempt |
| `secret_unreadable` | Pingra cannot decrypt the settings of the channel. Final: enter the URL of the channel again |
| `channel_disabled` | The channel was disabled. Final |
| `channel_deleted` | The channel was deleted. Final |
| `recipient_not_a_member` | Email only: the recipient does not belong to the organization any more. Final |
| `email_failed` | Email only: the mail server did not accept the message |
| `internal_error` | A fault of Pingra |
