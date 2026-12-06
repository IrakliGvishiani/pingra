# Using Pingra from code

Programs use **API keys**. A key belongs to an organization, has scopes, and works only on the endpoints listed below. The contract
of these endpoints is [docs/openapi/public-v1.json](openapi/public-v1.json) (OpenAPI 3.1). A test compares it with what the API
serves, so a change to the contract always shows up as a change to that file. In Development the API also serves it at
`/openapi/public-v1.json`, with Swagger UI at `/swagger`.

Decisions: [ADR 0018](adr/0018-api-keys.md) (keys), [ADR 0019](adr/0019-rate-limiting-with-gcra-on-redis.md) (rate limits),
[role-matrix.md](role-matrix.md#api-keys) (which endpoints accept keys).

The examples use the local API at `http://localhost:5080`. They need `curl` and `jq`.

## 1. Create a key (as Owner or Admin)

Keys are managed by people, never by keys. Sign in, then create the key. In the web client this is the **API keys** page.

```bash
API=http://localhost:5080/api/v1
TOKEN=$(curl -s "$API/auth/login" -H 'Content-Type: application/json' \
  -d '{"email":"owner@example.com","password":"<your password>"}' | jq -r .accessToken)
ORG=<organization id>

curl -s "$API/organizations/$ORG/api-keys" -H "Authorization: Bearer $TOKEN" -H 'Content-Type: application/json' \
  -d '{"name":"CI pipeline","scopes":["monitors:read","monitors:write","results:read"],"expiresAt":"2027-06-30T00:00:00Z"}'
```

Answer `201`:

```json
{
  "apiKey": {
    "id": "…", "name": "CI pipeline", "prefix": "pgr_<16 hex>",
    "scopes": ["monitors:read", "monitors:write", "results:read"],
    "createdAt": "…", "expiresAt": "2027-06-30T00:00:00+00:00", "lastUsedAt": null, "revokedAt": null
  },
  "key": "pgr_<16 hex>_<64 hex>"
}
```

`key` is shown **in this answer only**. Pingra stores only its SHA-256 hash and cannot show it again. Keep it in a secret store,
not in code. `expiresAt` is optional. The plan limits how many keys an organization has (Free 1, Pro 10; revoked keys do not count).

Revoke a key with `DELETE $API/organizations/$ORG/api-keys/<id>` (`204`). It is refused from the next request on.

## 2. Call the API with the key

Either header works:

```bash
KEY=<the key from step 1>   # e.g. read from your secret store
curl -s "$API/organizations/$ORG/monitors" -H "Authorization: Bearer $KEY"
curl -s "$API/organizations/$ORG/monitors" -H "X-Api-Key: $KEY"
```

Create a monitor (`monitors:write`):

```bash
curl -s "$API/organizations/$ORG/monitors" -H "Authorization: Bearer $KEY" -H 'Content-Type: application/json' \
  -d '{"name":"Website","url":"https://example.com/health","method":"GET","expectedStatus":"200-299","intervalSeconds":300}'
```

`201` with the monitor and a `Location` header. `intervalSeconds` must not be below the plan minimum (Free 300, Pro 30).

Read results, the newest first (`results:read`); `from` is included and `to` is not:

```bash
MONITOR=<monitor id>
curl -s "$API/organizations/$ORG/monitors/$MONITOR/results?from=2026-12-01T00:00:00Z&page=1&pageSize=50" \
  -H "Authorization: Bearer $KEY"
# {"items":[{"id":…,"checkedAt":"…","success":true,"statusCode":200,"responseMs":87,"errorType":null,"errorMessage":null}],
#  "page":1,"pageSize":50,"totalCount":…}
```

Other endpoints: pause, resume, check-now, delete, stats, charts and incidents. See the OpenAPI document; each operation names its
scope in `x-pingra-scope`.

## Scopes and endpoints

| Scope | Endpoints (below `/api/v1/organizations/{orgId}`) |
|---|---|
| `monitors:read` | `GET /monitors`, `GET /monitors/{id}` |
| `monitors:write` | `POST /monitors`, `PATCH`/`DELETE /monitors/{id}`, `POST /monitors/{id}/pause`, `/resume`, `/check-now` |
| `results:read` | `GET /monitors/{id}/results`, `/stats`, `/chart`, `GET /chart-summary` |
| `incidents:read` | `GET /incidents`, `GET /incidents/{id}` |

Scopes do not include each other: a key with only `monitors:write` cannot list monitors.

## Errors

Errors are `application/problem+json` with a stable `code`:

| Status | `code` | Meaning |
|---|---|---|
| 401 | `invalid_api_key` | Unknown, malformed, revoked or expired key. All four give the same answer. |
| 401 | `api_key_not_accepted` | This endpoint never accepts keys (account, members, invitations, keys, channels, status pages). |
| 403 | `insufficient_scope` | The endpoint accepts keys, but this key lacks the scope. |
| 404 | `not_found` / `monitor_not_found` / … | Also for another organization's ids or organization: a key never learns that they exist. |
| 429 | `rate_limited` | Too many requests, see below. |

## Rate limits and 429

Every request with a key takes one token from two buckets: the key's own (120 per minute) and the bucket shared by all keys of
the organization (the plan limit: Free 60, Pro 600 per minute). A request is counted against both or against neither. Buckets
refill continuously, so after a burst one request is allowed again every 60/limit seconds. Each answer carries:

```
X-RateLimit-Limit: 60          # the tightest bucket, requests per minute
X-RateLimit-Remaining: 0       # requests left in it
X-RateLimit-Reset: 60          # seconds until it is full again
```

When a bucket is empty:

```bash
curl -si "$API/organizations/$ORG/monitors" -H "Authorization: Bearer $KEY"
# HTTP/1.1 429 Too Many Requests
# Retry-After: 1
# X-RateLimit-Limit: 60
# X-RateLimit-Remaining: 0
# X-RateLimit-Reset: 60
# Content-Type: application/problem+json
#
# {"title":"Too many requests.","status":429,"detail":"Try again later.","code":"rate_limited",…}
```

Wait `Retry-After` seconds (whole seconds, rounded up) before the next request; a request after that wait is accepted. Requests
with a wrong or revoked key count against the client address (20 per minute, like sign-in), not against any key.
