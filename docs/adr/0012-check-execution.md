# ADR 0012: Check execution and the SSRF defense

- Status: Accepted
- Date: 2026-12-01

## Context

The Worker sends HTTP requests to URLs that users enter, with secrets that users store. Without care this is a server
that requests internal addresses for anybody (SSRF), forwards secrets to the wrong server, or is kept busy by one that
answers slowly or endlessly. What is protected and what is not is described in [ssrf.md](../ssrf.md).

## Decision

**The guard is where connections are opened.** `SocketsHttpHandler.ConnectCallback` (`GuardedConnector`) resolves the name
once, removes every address that the policy refuses, and connects to one of the remaining addresses. Checking the URL
earlier would be a second opinion about a different answer: names can resolve to something else a moment later (DNS
rebinding). With one resolution there is no gap. The handler has no proxy, no cookies and no automatic redirects.

**Addresses are denied by default.** `AddressClassifier` is a pure function in the domain. IPv4 has a list of networks that
are not public. IPv6 allows only `2000::/3`, without the special ranges in it. Addresses that carry an IPv4 address are
judged by that. A name whose last label is a number is refused before DNS is asked, because resolvers read some of them
as addresses that System.Uri does not recognize (`127.0.0.1.`, `08.0.0.1`).

**The only exception is for the demo.** `Checks:AllowedPrivateHosts` names hosts that may be loopback, private or unique-local,
never link-local and never a metadata service. Outside Development, API and Worker refuse to start with anything but `demo-target` in it.

**Ports of other services are blocked** (`Checks:BlockedPorts`, a list that replaces the default). Other ports stay allowed, because APIs
run on many. Only a host of the exception above may use a blocked port.

**Redirects are followed by us**, at most five, each through the same guard and the same URL rules as a monitor. A status
that the monitor expects is the answer and is not followed. Towards another origin, secret headers are dropped, and
`Authorization`, `Cookie` and `Proxy-Authorization` whether they are marked as secret or not. They do not come back when the
chain returns. 301, 302 and 303 turn POST into GET without a body. 307 and 308 keep both, and
with a body they are `Blocked` when they lead to another origin.

**Everything is limited.** One timeout for the whole chain including the body, 10 s to connect (5 s per address), 32 KB of response headers,
64 KB of decompressed body. The body is only read when a text is expected, and never for HEAD. What is not read is not
drained, the connection is closed.

**Results are data.** The executor returns an answer or a failure and throws only for cancellation. Messages are our own,
at most 200 characters, without addresses, headers, bodies or URLs. An unreadable secret is a `ConfigurationError`.
Like `InternalError` it is a fault of Pingra (`ConcernsTarget` is false): recorded and explained to the user, but it moves no state, opens
no incident and is not part of the uptime. Otherwise a wrong key would report every monitor with a secret as down.

**Rules are separate objects** (`ICheckRule`). A new expectation is a new class and a registration. The first rule that fails
is reported: status, time, text.

**The state machine is on the aggregate.** `RecordCheck` counts and returns a `StateTransition`; what it means (incidents,
alerts) is decided elsewhere. `ScheduleNext` adds one interval to now, so missed runs are not caught up.

## Consequences

- The response time is measured from the start to the headers of the last answer. It contains DNS, connecting and all
  redirects, but not the body.
- One handler serves all monitors. Connections are reused for at most 30 s and only for the same scheme, host and port. They carry no
  credentials, cookies or client certificates, so nothing leaks between organizations.
- Requests use HTTP/1.1. This keeps the connection handling simple to reason about.
- An address gets 5 s to connect (`Checks:AddressConnectTimeout`), all addresses of a name together 10 s.
- The body is decoded as UTF-8. Texts in other encodings are only found when they are ASCII.
- Content headers (for example `Content-Type`) are sent only with POST.
- `IEndpointConnector` exists so that tests see where the guard connects to, and so that no test can reach the internet.
