# SSRF: threat model

Users decide which URLs the Worker requests: the URLs of monitors, and since phase 4 the URLs of webhook channels (the second
outbound surface, see below). Both use the same client and the same guard (`GuardedHttp`, `GuardedConnector`). This document says what they cannot do with it, and what they still can.
Decisions: [ADR 0012](adr/0012-check-execution.md). Vectors: `tests/shared/ip-addresses.json`.

## What an attacker wants

1. Reach internal services or cloud metadata through the Worker, and read answers or learn what exists.
2. Receive the secrets that other members of the organization stored.
3. Make the Worker unavailable, or use it against others.

## What is blocked

| Attack | Defense |
|---|---|
| A URL with an internal address, in any spelling (decimal, hex, octal, short, mapped, with a trailing dot) | Every address is classified when the connection is opened. Names that end in a number are refused before DNS |
| A name that resolves to an internal address | The same classification. From a mixed answer only the public addresses are used |
| DNS rebinding | One resolution. The connection goes to the address that was checked |
| Redirect to an internal address or to another scheme | Every hop has the same URL rules and the same guard |
| Cloud metadata (`169.254.169.254`, `fd00:ec2::254`, `100.100.100.200`, `192.0.0.192`) | Link-local, unique-local, shared and protocol ranges are blocked, also for allowed hosts |
| IPv6 forms of IPv4 (mapped, compatible, NAT64) | Judged by the embedded address. 6to4 and Teredo are blocked |
| Talking to mail servers, databases, caches and remote access, or scanning for them | Well-known ports that are not HTTP are blocked before DNS is asked (`Checks:BlockedPorts`) |
| A proxy from the environment | Proxies are off |
| Host header, smuggling headers | Forbidden by the domain, together with CR and LF |
| Moving a monitor to another server to receive its secrets | Secrets do not follow a new origin (ADR 0010) |
| A redirect to another origin to receive secrets | Secret headers, `Authorization`, `Cookie` and `Proxy-Authorization` are dropped and do not come back |
| A redirect to another origin to receive the POST body | 307 and 308 to another origin are `Blocked` when there is a body, the others drop it |
| An open redirect on the monitored server | The same: the other origin gets no credentials |
| Slow, endless or compressed answers | One timeout for everything, 64 KB of decompressed body, 32 KB of headers, nothing is drained |
| Reading answers | No response body or header is stored. Results contain status, time, an error type and a text of our own |

IPv4 blocked: `0/8`, `10/8`, `100.64/10`, `127/8`, `169.254/16`, `172.16/12`, `192.0.0/24`, `192.0.2/24`, `192.88.99/24`, `192.168/16`,
`198.18/15`, `198.51.100/24`, `203.0.113/24`, `224/4`, `240/4`. IPv6: everything outside `2000::/3`, and in it `2001::/23` (with Teredo),
`2001:db8::/32`, `2002::/16`, `3fff::/20`.

## Webhooks

Owners and Admins decide where webhooks are posted to. Everything in the table above that concerns addresses, names, ports, proxies and
TLS holds for them, because it is the same client. In addition:

| Attack | Defense |
|---|---|
| A redirect to an internal address, or to another server that should receive a signed message | Redirects are never followed. The target of a redirect is not even resolved |
| Plain http, to read or change messages on the way | Only https. Exception: the hosts in `Checks:AllowedPrivateHosts`. Checked when the channel is saved and again when a message is sent |
| A URL that was written past the API | Parsed again when a message is sent |
| Using the Worker to send requests of one's own choice | Method, headers and body are fixed. The body is JSON written by Pingra, in which only the names and the URL of the monitor are free text |
| Reading answers | The body is not read. Only a code is stored (`status_503`, `blocked`, …), no text of the other side |
| Slow or endless answers | 10 s until the headers arrive, then the connection is closed |
| Reading the URL (it often contains a token) in the API, the database, the audit or logs | Encrypted, shown as scheme and host, decrypted by the sender only |
| Receiving mail for somebody else's organization, or after leaving it | Email goes to confirmed members only, checked when the channel is saved and again when a message is sent |

What remains: the stored code tells whether a public port is open, like the error type of a check, and a failing webhook is sent up to
six times. Another organization's public webhook can be addressed, but without its secret the signature is wrong.

## The request runner

Members send one request of their own choice from the API and see the answer (ADR 0023, docs/request-runner.md). This is the most
open use of the client, so it gets no rules of its own: the same `GuardedHttp` and `GuardedConnector`, the same `Checks`
options, and the same allow-list for private hosts as monitors. A host that monitors may reach, the runner may reach, and no other.
In addition:

| Attack | Defense |
|---|---|
| Loopback, private ranges, metadata, in any spelling or through DNS | The guard, at connect time, for the one address that is connected (`blocked_address`) |
| Ports of other services (SSH, SMTP, databases, Redis, …) | Refused before DNS is asked (`blocked_port`) |
| DNS rebinding | One resolution per connection; the address that was checked is the one connected |
| A redirect into the internal network | Redirects are followed by Pingra, at most 5, and every hop passes the URL rules and the guard again. Every hop is reported |
| A redirect to another scheme, to a URL with credentials, or to a URL that is not valid for a monitor | `redirect_blocked` |
| A redirect that carries the member's secrets to another server | Secret and secret-like headers stay with the origin of the request; they are not sent to another origin and do not come back when the chain returns. A 307 or 308 with a body to another origin is refused |
| Sending the caller's credentials to the target | Every request is built from scratch: no access token, refresh cookie or API key of Pingra is ever sent |
| Header smuggling, fake origins | `Host`, `Content-Length`, `Transfer-Encoding`, `Connection`, `Upgrade`, `Keep-Alive`, `TE`, `Trailer`, `Proxy-*`, `Sec-*`, `Accept-Encoding`, `Expect`, `Forwarded`, `X-Forwarded-*` and `X-Real-IP` are refused (400); values are printable ASCII |
| Large or endless answers, compression bombs | 20 s in total, 10 s to connect; at most 1 MB of body after decompression is read, the rest is not; headers at most 32 KB |
| An answer that attacks the browser of the member | Text is returned as a JSON string and shown as text; other types are described (type and size) and their bytes are not returned |
| Using Pingra as a proxy for programs | API keys are refused on every runner route (`401 api_key_not_accepted`) |
| Volume | Per member 30 a minute and 1,000 a day across organizations; per organization the plan's limits (Free 10/100, Pro 60/2,000) |
| Reading secrets later in the history, the audit or logs | Secret values are not stored at all; the audit records method, host, outcome and time only; no log line names a request |

What remains: the runner shows whole answers of public hosts, also of pages that only the API's address may see (IP allow-lists of
third parties), and it tells which public ports are open. The API now needs the same egress firewall as the Worker.

## What is NOT protected

- **Public addresses.** Any public host can be requested, on every port that is not blocked. Status, time and the difference between
  `Connect`, `Timeout` and `Tls` show whether such a port is open, so the Worker can be used for slow port scans. The interval and the
  plan limit bound the rate.
- **Our own public services.** A public address of this installation (load balancer, API) can be requested like any other.
  Services must not trust a request because it comes from the Worker's address.
- **Networks that use public addresses internally**, or a NAT64 prefix of their own inside `2000::/3`. The Worker's network should also
  have an egress firewall. The guard does not replace it.
- **Text search as an oracle.** "Response contains" answers yes or no about a public page, also one that only the Worker's
  address may see (IP allow-lists of third parties).
- **Timing of DNS.** The difference between `Dns` and `Blocked` shows whether the Worker's resolver knows a name, so internal names can be
  guessed. Every check also sends DNS queries that the owner of a domain can see.
- **Plain headers** (other than the three above) are sent to another origin after a redirect. They are not secrets by definition.
- **Secrets over http.** A monitor may use http, then its headers are readable on the way. A redirect from https to http is another
  origin and gets no credentials.
- **Same origin.** Whoever controls another path of the same origin receives the credentials after a redirect there.
- **TLS.** Certificates are validated, revocation is not checked. Protocol versions are those of the operating system.
- **Tunnels that look like public addresses.** ISATAP and other transition mechanisms with addresses inside `2000::/3` cannot be
  recognized.
- **The demo host.** In Development, whoever can create monitors or run requests reaches loopback and private addresses of `localhost` and
  `demo-target`, every port, also the blocked ones. Development installations must not be exposed.
- **A host name on the allow-list depends on DNS.** Whoever controls the resolver can point `demo-target` to a private address.
