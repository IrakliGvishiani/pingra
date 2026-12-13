# Request runner

Members send one HTTP request from the Pingra server and see the answer, like a small Postman. One request at a time: no
collections, scripts, environments or cookies kept between runs. Why it is built this way, and why the history keeps no secrets:
ADR 0023. The SSRF defenses are in docs/ssrf.md ("The request runner").

## Who

Owners, Admins and Members of the organization (`OrganizationAction.RunRequests`). Every one of them sees the whole history of
the organization; a Member deletes only their own runs, and only Owners and Admins delete the runs of others or clear the history
(`OrganizationAction.ManageRequestHistory`). Viewers get `403 forbidden`, users of another
organization get `404`. API keys are never accepted, whatever their scopes: `401 api_key_not_accepted` (docs/role-matrix.md).

## Endpoints

All of them are below `/api/v1/organizations/{orgId}/requests`.

| Endpoint | What it does |
|---|---|
| `POST /run` | Sends the request, stores it in the history and returns the result (`200`, also when the target failed) |
| `GET /history?page=1&pageSize=20` | The history, newest first |
| `GET /history/{id}` | One run of the history |
| `DELETE /history/{id}` | Deletes one run (`204`; audit `request_run.deleted`). Members only their own runs, Owners and Admins any (`403 forbidden`) |
| `DELETE /history` | Deletes every run of the organization (`204`; audit `request_history.cleared` with the count). Owners and Admins only (`403 forbidden`) |
| `POST /monitor` | Creates a monitor from a run of the history or from a request (`201`) |

### Running a request

```json
{
  "method": "POST",
  "url": "https://api.example.com/items",
  "query": [{ "name": "page", "value": "2" }],
  "headers": [{ "name": "Accept", "value": "application/json" }, { "name": "X-Tenant", "value": "...", "isSecret": true }],
  "body": { "type": "json", "content": "{\"name\":\"widget\"}" },
  "auth": { "type": "bearer", "token": "..." }
}
```

- `method`: `GET`, `POST`, `PUT`, `PATCH`, `DELETE`, `HEAD` or `OPTIONS`.
- `url`: `http` or `https` only, the same rules as the URL of a monitor. The `query` pairs are encoded and appended.
- `body.type`: `none`, `json` (must be valid JSON), `text`, or `form` (pairs in `body.form`, sent as
  `application/x-www-form-urlencoded`). A body is allowed for POST, PUT, PATCH and DELETE only. `Content-Type` is set from the
  type unless a header sets it.
- `auth.type`: `bearer` (`token`) or `basic` (`username`, `password`). Either one becomes an `Authorization` header that is
  treated as a secret. Sending `auth` together with an `Authorization` header is refused.
- `isSecret` marks a header whose name does not say it is a secret. Its value is then not stored, and it is not sent to another
  origin after a redirect.

Invalid input is `400 validation_failed` with field errors, for example `headers[0].name` `forbidden_header`, `body` `too_long`,
`headers` `too_many`, `url` `scheme_not_allowed`. Nothing is sent and nothing is stored.

### The result

```json
{
  "historyId": "…",
  "result": {
    "statusCode": 201, "reason": "Created",
    "timings": { "totalMs": 84, "headersMs": 80, "bodyMs": 4 },
    "size": 16, "truncated": false,
    "redirects": [{ "statusCode": 302, "location": "https://api.example.com/items/" }],
    "headers": [{ "name": "Content-Type", "value": "application/json" }], "headersTruncated": false,
    "contentType": "application/json",
    "body": "{\"created\":true}", "bodyNotShown": null,
    "error": null
  }
}
```

- `body` is text and must be shown as text, never as HTML. Text types are `text/*`, JSON, XML, JavaScript, form data and
  `+json` and `+xml` types. Without a type, a body is text if it is valid UTF-8 without NUL characters.
- Any other body is not returned: `body` is null and `bodyNotShown` is `binary`. `contentType` and `size` still describe it.
  An empty answer, and every answer to HEAD, has `bodyNotShown: "empty"`.
- `size` counts the bytes that were read after decompression. `truncated` means the answer was longer than the limit and the
  rest was not read.
- `error` is set when there is no answer. It has a stable `code` and a message.

| Code | Meaning |
|---|---|
| `blocked_address` | The address is loopback, private, link-local, metadata or otherwise not public (unless the host may be private, see below) |
| `blocked_port` | A port of another service (SSH, mail, databases, Redis, …) |
| `dns_failed` | The name could not be resolved |
| `connection_refused` | Nothing listens on the port |
| `connection_failed` | Another network failure |
| `tls_error` | The TLS handshake failed, for example an invalid certificate |
| `timeout` | No complete answer within the time limit |
| `too_many_redirects` | More redirects than allowed |
| `redirect_blocked` | A redirect to another scheme, to a URL with credentials or that is invalid, or a 307 or 308 that would take the body to another origin |
| `response_too_large` | The headers of the answer are larger than 32 KB |
| `decompression_failed` | The answer claims a compression that it does not have |
| `cancelled` | Only in the history and the audit: the client went away during the run (Cancel in the web page), see below |

A refusal of the rate limits is not a result: `429 rate_limited` with `Retry-After` in seconds. Nothing is sent or stored.

## Limits

The `RequestRunner` section of the configuration. Every value has a range, so a setting cannot open the runner up.

| Setting | Default | Range | Meaning |
|---|--:|--:|---|
| `Timeout` | 00:00:20 | 1 s – 60 s | the whole run, redirects included |
| `ConnectTimeout` | 00:00:10 | 1 s – 30 s | one connection |
| `MaxRedirects` | 5 | 0 – 10 | redirects followed |
| `MaxRequestBodyBytes` | 262144 | 0 – 1 MB | request body (UTF-8 bytes) |
| `MaxResponseBytes` | 1048576 | 1 KB – 10 MB | response body read, after decompression |
| `MaxRequestHeaders` | 30 | 0 – 100 | headers of the request, `Authorization` from `auth` included |
| `MaxRequestHeaderBytes` | 16384 | 256 – 64 KB | names and values of the headers together |
| `MaxResponseHeaders` | 100 | 1 – 500 | headers returned, then `headersTruncated` |
| `MaxUrlLength` | 2048 | 64 – 2048 | the URL with its query |
| `MaxQueryParameters` | 50 | 0 – 200 | `query` pairs |
| `HistoryBodyBytes` | 16384 | 0 – 256 KB | a larger body is not stored in the history |
| `UserRunsPerMinute` | 30 | 1 – 10,000 | per member, across all organizations |
| `UserRunsPerDay` | 1000 | 1 – 10,000 | per member, across all organizations |

Response headers are limited to 32 KB by the client of the check engine. The runs per minute and per day of an organization,
and the size of its history, are plan limits (docs/plans.md). A day is a bucket that refills over 24 hours, not a calendar day.

Private hosts: the runner follows `Checks:AllowedPrivateHosts`, the rule of the monitors. In Development that is `localhost`
and `demo-target`. Outside Development the startup guard allows only `demo-target`. Metadata and link-local addresses are
blocked for every host.

## Headers that cannot be set

`Host`, `Content-Length`, `Transfer-Encoding`, `Connection`, `Upgrade`, `Keep-Alive`, `TE`, `Trailer`, every `Proxy-*` and `Sec-*`
header, `Accept-Encoding`, `Expect`, `Forwarded`, every `X-Forwarded-*` header and `X-Real-IP`. They belong to the client or
the connection, or they fake an origin. `Accept-Encoding` is set by Pingra (gzip, deflate, brotli). The answer is decompressed
before the limit is counted. Duplicate names are refused. `User-Agent` is `Pingra/1.0` unless the member sets one.

No header, cookie, token or key of Pingra is ever sent. Every request is built from scratch.

## History

The last runs of the organization, as many as the plan allows (Free 20, Pro 200). Older ones are deleted when a run is added,
and the retention job deletes runs older than the plan's raw retention (docs/retention.md). A run of the history has the method,
URL, headers, body type, body, status or error code, duration, time and the member who ran it. The answer of the target is not
stored.

**A cancelled run.** When the client aborts (Cancel in the web page, or a closed connection), the token of the request stops the
outbound request at once, also a body that is still being read. The target may already have received the request, so the run
is not dropped: it is stored with status `null` and error code `cancelled`, and audited as, for example,
`GET api.example.com cancelled 1234 ms`. It is never stored as an answer, and nobody gets a response. Cancelling therefore
does not hide a request from the history or the audit. The run counts against the run limits like any other.

Secret values are not stored at all (ADR 0023):

- headers marked as secret, `Authorization` from `auth`, and every header whose name contains `authorization`, `cookie`,
  `token`, `secret`, `password`, `passwd`, `key`, `auth`, `session`, `credential` or `signature`. The name is kept and
  `valueStored` is false;
- query parameters, form fields and JSON properties (at any depth) with such names: the value becomes `***`;
- a JSON body that cannot be parsed, or a body longer than `HistoryBodyBytes`: the body is not stored (`bodyOmitted`).

Names are only a heuristic. A token under another name, in the path, or in a text body is stored. Mark such headers as
secret.

## The web page

**Requests** in the navigation (Owners, Admins, Members). Editor with method, URL and the tabs Params, Headers (with **Secret**),
Body and Auth. **Send** (Ctrl+Enter) shows a loading state and **Cancel** (Escape), which aborts the HTTP request; the server then
stops the run. The answer shows status, time, size and the tabs Body (JSON pretty-printed, other text as it came, notices for
truncated, binary and empty), Headers and Redirects. Everything from the target is bound as text. No HTML is rendered, and nothing
becomes a link. A run without an answer shows its code (`blocked_address`, …) with an explanation. Invalid input lists every
field error with its place and code.

- **History:** pressing a run loads it into the editor. Values that were never stored are empty and marked. **Send** waits until
  they are typed again.
- **Copy as curl:** a command for a POSIX shell. When the request has secret values (the same name heuristic as the history, plus
  headers marked as secret and Auth), a dialog names them. The copy has `<secret>` in their place unless *Include the secret
  values* is ticked. A JSON body that cannot be parsed is replaced as a whole, because it may hide a secret.
- **Create monitor:** a dialog shows, before anything is created, what will be converted and what will not (values that the
  history did not keep are left out). A method other than GET, HEAD or POST cannot be converted. After creating, the page shows
  `notConverted` of the answer together with what was left out, and links to the monitor.

## Turning a request into a monitor

`POST /monitor` with either `historyId` or `request` (the input of `/run`), and `name` and `intervalSeconds`. The rules of
creating a monitor apply: plan limit (`403 plan_limit_reached`), shortest interval, URL rules. Secret headers of a `request` are
stored encrypted, as for every monitor (ADR 0010).

- Monitors support GET, HEAD and POST. Other methods are refused with `400` `method` `not_supported_by_monitors`.
- Headers, query and body are carried over. Secret and secret-like headers become secret headers of the monitor.
- From the history, values that were never stored cannot be carried over. The query parameter, header or body is left out,
  and the answer lists it in `notConverted` (`query:token`, `header:Authorization`, `body`) with the reason. Add them to the
  monitor afterwards.
- Redirects, timings and the answer are not part of a monitor. The monitor sends its own checks, with its own timeout and
  assertions.

## Traces

- Audit log: `request.ran` for every run that was sent or refused by the guard, with method, host, status or error code and time,
  for example `POST api.example.com 201 84 ms`. No path, no query, no headers, no body.
- Metric: `pingra.request_runner.runs` (meter `Pingra.RequestRunner`) by `outcome`: `response`, an error code (`cancelled` included), `invalid` or
  `rate_limited`.
- No log line names a request.
