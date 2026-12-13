# ADR 0023: The request runner, and why its history keeps no secrets

- Status: Accepted
- Date: 2026-12-13

## Context

Members want to try a request before they turn it into a monitor: send one GET, POST, PUT, PATCH, DELETE, HEAD or OPTIONS to a
URL of their choice and see the answer, like a small Postman. That makes the server an HTTP client that sends what a user wants,
wherever they want, and shows the answer. In other words, an open proxy. It is the most dangerous feature of Pingra. Checks
(ADR 0012) and webhooks only show a status and a code. The runner shows the whole answer: headers and up to a megabyte of body.

The specification lists a "full Postman" as a non-goal. The runner stays small on purpose: one request at a time. It has no
collections, no scripts, no environments and no cookies kept between runs.

## Decision

**One client, one guard.** The runner uses the client and the SSRF guard of the check engine, `GuardedHttp` and
`GuardedConnector`, with the same `Checks` options. It writes no second implementation. Each connection resolves the name once.
Each address is classified when the connection is opened. Blocked ranges and ports apply. The proxy is off, and there are no
cookies. Every redirect hop goes through the same URL rules and the guard again. Secrets and the body never follow to another
origin.

**Private addresses: the rule of the monitors.** A private, loopback or unique-local address is reached only when its host is
in `Checks:AllowedPrivateHosts`. Outside Development the startup guard allows only `demo-target` there. Link-local, metadata
and the other special ranges stay blocked even for those hosts. The runner gets no allow-list of its own. A host the check
engine may reach, the runner may reach, and no other. In the Compose demo a member can therefore run requests against
`demo-target`, exactly as their monitors can.

**In the API, synchronously.** The answer is wanted now, so the API sends the request itself and does not go through the Worker.
This makes the API a second process with outbound traffic to arbitrary hosts. It needs the same egress firewall as the Worker
(docs/ssrf.md). The time is bounded: 20 seconds in total and 10 seconds to connect, both configurable. History and audit are
written in one short transaction after the answer. The outbound request runs outside any transaction or lock.

**Limits (`RequestRunner` options, docs/request-runner.md).**
- Request body: 256 KB.
- Response body: 1 MB after decompression. More is not read, and the result is marked `truncated`.
- Request headers: 30, together 16 KB.
- Response headers: at most 32 KB (the client) and at most 100 returned.
- URL: 2,048 characters, never more than for a monitor.
- Query parameters: 50.
- Redirects: 5.
- Every range is bounded, so configuration cannot open the runner up.

**Headers.** The runner refuses the headers that the client or the connection owns, or that smuggle requests or fake origins:

- `Host`, `Content-Length`, `Transfer-Encoding`, `Connection`, `Upgrade`, `Keep-Alive`, `TE`, `Trailer`;
- `Proxy-*` and `Sec-*`;
- `Accept-Encoding`: the client decompresses and counts the limit after decompression;
- `Expect`, `Forwarded`, `X-Forwarded-*` and `X-Real-IP`.

Values are printable ASCII. The runner builds every request from scratch, so the caller's access token, refresh cookie or API
key never reaches the target. `User-Agent` is `Pingra/1.0` unless the member sets one.

**Answers.** Text types are returned as a string, which clients show as text, never as HTML. Every other type, and anything
without a type that is not UTF-8 text, is described by content type, size and `bodyNotShown: "binary"`, and its bytes are not
returned. A failure is a result with a stable code: `blocked_address`, `blocked_port`, `dns_failed`, `connection_refused`,
`connection_failed`, `tls_error`, `timeout`, `too_many_redirects`, `redirect_blocked`, `response_too_large` or
`decompression_failed`. The message is our own text and contains no address.

**The history keeps no secret values.** It holds the last N runs of an organization (a plan limit). Every member who may run
requests reads it. Before storing, the runner drops the value of every header that is secret or has a secret-like name
(`Authorization`, `Cookie`, names containing `token`, `secret`, `password`, `key`, `auth`, `session`, `credential` or
`signature`), and replaces the values of query parameters and form or JSON fields with such names with `***`. The answer of
the target is never stored, only its status, the error code and the time.

We considered the alternative, encrypting the values with `ISecretProtector` as monitors do, and rejected it:

- A run in the history can be loaded and sent again by any member, to any URL. If the server could decrypt stored secrets for
  that, one member could send another member's token to a server of their own choice, and only an origin binding would stop
  it. Monitors have that binding (ADR 0010), at the cost of a careful set of rules. The history does not need it, because
  there is nothing to decrypt.
- Encrypted values in a table that is shared by the whole organization and kept for days are still a store of credentials. The
  safest secret is one that was never written.
- The cost is small. Loading a run from the history brings back every header name with an empty value, to be typed again.
  Turning a run into a monitor names the parts it could not carry over (`notConverted`).

**Abuse limits.** A run takes from four token buckets on the shared rate limiter (ADR 0019), all or none:

- per member, a minute and a day (configuration: 30 and 1,000, across organizations, so that many organizations do not
  multiply what one person can send);
- per organization, a minute and a day (plan: Free 10 and 100, Pro 60 and 2,000).

A day is a bucket that refills continuously over 24 hours, not a calendar day. A refusal is `429 rate_limited` with
`Retry-After`. Nothing is sent, stored or audited for it. Input that is refused (400) takes nothing from the buckets.

**Who.** Owners, Admins and Members (`OrganizationAction.RunRequests`), as for monitors. Viewers get 403. Members delete their own runs of the history; Owners and Admins delete any run and clear it. An API key is refused
with 401 `api_key_not_accepted` before anything is looked up. The runner is a tool for people, and a key with the runner
would be a proxy for programs. An architecture test pins the six routes and that none accepts a key.

**Traces of a run.** The audit log records `request.ran` with method, host, status or error code, and the time, for example
`POST api.example.com 201 84 ms`. It never records the path, the query, headers or a body. The metric
`pingra.request_runner.runs` counts runs by outcome and never records a host. The runner writes no log lines about requests.
A run that the client cancels is stopped at once (the token of the HTTP request reaches the outbound call). It is recorded and
audited with the error code `cancelled`, not dropped: the target may have received the request, and a member must not be able
to send requests without a trace by cancelling them.

**History table.** `request_runs` is a tenant table with the query filter and row level security (ADR 0020). The newest N runs of
the plan are kept, trimmed when a run is added, and the retention job deletes runs older than the raw retention of the plan.

## Consequences

- The runner can reach every public host, on every port that is not blocked, and shows the answer. The guard protects the
  internal network and metadata. It does not protect the internet from a member: the limits bound the rate. The runner can be
  used to read pages that only the server's address may see, such as IP allow-lists of third parties (docs/ssrf.md).
- Recognizing secrets by their name is a heuristic. A token under an innocent name (`X-Foo: <token>`), in a text body or in the
  path of the URL is stored. Members can mark a header as secret, and the documentation says so.
- With Redis unavailable, the limits are per API instance (ADR 0019).
