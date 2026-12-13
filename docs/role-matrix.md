# Role matrix

Roles belong to a membership (one user in one organization) and are read from the database on every request. They are
never part of a token, so a change applies at once. The single definition in code is
`Pingra.Domain.Organizations.OrganizationPermissions`.

| Action | Endpoint (below `/api/v1/organizations/{orgId}`) | Owner | Admin | Member | Viewer | Not a member |
|---|---|:-:|:-:|:-:|:-:|:-:|
| View organization | `GET /` | yes | yes | yes | yes | 404 |
| List members | `GET /members` | yes | yes | yes | yes | 404 |
| Leave | `DELETE /members/me` | yes ¹ | yes | yes | yes | 404 |
| Update name, slug | `PATCH /` | yes | 403 | 403 | 403 | 404 |
| Delete organization | `DELETE /` | yes | 403 | 403 | 403 | 404 |
| Transfer ownership | `POST /transfer-ownership` | yes | 403 | 403 | 403 | 404 |
| Change a role | `PATCH /members/{userId}` | yes ¹ | 403 | 403 | 403 | 404 |
| Remove an Owner or Admin | `DELETE /members/{userId}` | yes ¹ | 403 | 403 | 403 | 404 |
| Remove a Member or Viewer | `DELETE /members/{userId}` | yes | yes | 403 | 403 | 404 |
| List invitations | `GET /invitations` | yes | yes | 403 | 403 | 404 |
| Invite an Admin | `POST /invitations` | yes | 403 | 403 | 403 | 404 |
| Invite a Member or Viewer | `POST /invitations` | yes | yes | 403 | 403 | 404 |
| Invite an Owner | `POST /invitations` | 400 | 400 | 403 | 403 | 404 |
| Revoke an invitation | `DELETE /invitations/{id}` | yes | yes | 403 | 403 | 404 |
| List, view monitors | `GET /monitors`, `GET /monitors/{id}` | yes | yes | yes | yes | 404 |
| Create a monitor | `POST /monitors` | yes ² | yes ² | yes ² | 403 | 404 |
| Edit a monitor | `PATCH /monitors/{id}` | yes | yes | yes | 403 | 404 |
| Pause, resume a monitor | `POST /monitors/{id}/pause`, `/resume` | yes | yes | yes | 403 | 404 |
| Delete a monitor | `DELETE /monitors/{id}` | yes | yes | yes | 403 | 404 |
| See results and statistics | `GET /monitors/{id}/results`, `/stats` | yes | yes | yes | yes | 404 |
| Check now | `POST /monitors/{id}/check-now` | yes ³ | yes ³ | yes ³ | 403 | 404 |
| List, view incidents | `GET /incidents`, `GET /incidents/{id}` | yes | yes | yes | yes | 404 |
| List, view channels | `GET /channels`, `GET /channels/{id}` | yes | yes | yes ⁴ | yes ⁴ | 404 |
| Create a channel | `POST /channels` | yes ² | yes ² | 403 | 403 | 404 |
| Edit, delete a channel | `PATCH`, `DELETE /channels/{id}` | yes | yes | 403 | 403 | 404 |
| Send a test | `POST /channels/{id}/test` | yes ⁵ | yes ⁵ | 403 | 403 | 404 |
| Rotate the signing secret | `POST /channels/{id}/rotate-secret` | yes | yes | 403 | 403 | 404 |
| See the channels of a monitor | `GET /monitors/{id}/channels` | yes | yes | yes | yes | 404 |
| Choose the channels of a monitor | `PUT /monitors/{id}/channels` | yes | yes | yes | 403 | 404 |
| List, view status pages | `GET /status-pages`, `GET /status-pages/{id}` | yes | yes | yes | yes | 404 |
| Create a status page | `POST /status-pages` | yes ² | yes ² | 403 | 403 | 404 |
| Edit, delete a status page | `PUT`, `DELETE /status-pages/{id}` | yes | yes | 403 | 403 | 404 |
| Publish, unpublish a status page | `POST /status-pages/{id}/publish`, `/unpublish` | yes ⁶ | yes ⁶ | 403 | 403 | 404 |
| List API keys | `GET /api-keys` | yes | yes | 403 | 403 | 404 |
| Create an API key | `POST /api-keys` | yes ² | yes ² | 403 | 403 | 404 |
| Revoke an API key | `DELETE /api-keys/{id}` | yes | yes | 403 | 403 | 404 |
| Run a request (request runner) | `POST /requests/run` | yes ⁷ | yes ⁷ | yes ⁷ | 403 | 404 |
| List, view the request history | `GET /requests/history`, `GET /requests/history/{id}` | yes | yes | yes | 403 | 404 |
| Delete one of one's own runs | `DELETE /requests/history/{id}` | yes | yes | yes | 403 | 404 |
| Delete the run of somebody else | `DELETE /requests/history/{id}` | yes | yes | 403 | 403 | 404 |
| Clear the whole history | `DELETE /requests/history` | yes | yes | 403 | 403 | 404 |
| Create a monitor from a request | `POST /requests/monitor` | yes ² | yes ² | yes ² | 403 | 404 |

¹ At least one Owner must remain, otherwise `409 last_owner`.

² Up to the limit of the plan, otherwise `403 plan_limit_reached`. Paused monitors count; for API keys, revoked keys do not.

³ Once in ten seconds for each monitor, otherwise `409 check_now_too_soon`. Paused monitors: `409 monitor_paused`.

⁴ Email addresses are masked. The URL of a webhook is masked for everybody, also for Owners.

⁵ Once in ten seconds for each channel, otherwise `409 test_too_soon`. Disabled channels: `409 channel_disabled`.

⁶ A page needs at least one monitor to be published, and a published page cannot lose its last one: `409 status_page_empty`.

⁷ Within the run limits of the member and of the plan, otherwise `429 rate_limited` with `Retry-After` (docs/request-runner.md).

Every signed-in user can create organizations, list their own, and accept invitations sent to their own email address.
`POST /api/v1/invitations/preview` needs no sign-in: possession of the token is the authorization.
`GET /api/v1/public/status/{slug}` needs no sign-in and shows only published pages, with public fields only (ADR 0017).

Rules that the specification leaves open:

- Only Owners update the organization. Admins invite only roles below their own, so an Admin cannot create more Admins.
- Ownership is never given by invitation, only by a role change or a transfer. After a transfer the old Owner is Admin.
- Every member can leave. The last Owner cannot.
- Monitors are the daily work of a team, so Members manage them. Secret header values are not shown to anybody, also not
  to Owners.
- Nobody can move a stored secret to another server. When the origin (scheme, host or port) of a monitor changes, every
  secret header has to be entered again (400 `secret_header_value_required`), or be left out of the `headers` list, which
  deletes it. Changing only the path or the query keeps stored secrets. This holds for every role, also for Owners.
- The signing secret of a webhook is in two answers only: after creating the channel and after rotating. Nobody can read it again.
- Members choose which channels are told about a monitor, but do not see complete addresses.
- Status pages speak for the organization to the public, so only Owners and Admins change, publish or delete them. Everybody in
  the organization sees them, also drafts.
- API keys act for the organization without a person, so only Owners and Admins see, create and revoke them. A key belongs to
  the organization, not to the member who created it: it keeps working when that member leaves, until somebody revokes it.
- The request runner makes the server send a request of the member's choice, so it needs the same role as managing monitors.
  Viewers only read, and the history contains URLs and request bodies of other members, so it is not shown to them either. The
  history is shared within the organization: every member sees the runs of every other member, and loads them again. A Member
  deletes only their own runs; Owners and Admins delete any run and clear the history. Secret values are never stored, so
  there is nothing of another member to reuse (ADR 0023).
- The web client follows this (permissions.ts, `run-requests` and `manage-request-history`). The **Requests** link is there for
  Owners, Admins and Members only. A Member sees a delete button only on runs whose `userId` is their own. Owners and Admins see
  it on every run, and **Clear history**. Hiding is not the protection: the API answers `403 forbidden` either way.

## Platform admin

The platform admin flag (`users.is_platform_admin`) is separate from the roles: it belongs to a user, not to a membership, and
gives no role in any organization. It allows exactly these endpoints, which cross tenants (docs/plans.md):

| Action | Endpoint | Platform admin | Any other signed-in user (whatever their roles) | API key (any scope, any creator) | Anonymous |
|---|---|:-:|:-:|:-:|:-:|
| List all organizations | `GET /api/v1/admin/organizations?page&pageSize` | yes | 403 | 401 `api_key_not_accepted` | 401 |
| List the plans and their limits | `GET /api/v1/admin/plans` | yes | 403 | 401 `api_key_not_accepted` | 401 |
| Assign a plan | `PATCH /api/v1/admin/organizations/{organizationId}/plan` | yes | 403 | 401 `api_key_not_accepted` | 401 |

- **The flag is read from the database on every admin request** (policy `PlatformAdmin`). The access token also carries a
  `platform_admin` claim, but a token keeps it for its whole lifetime (15 minutes) after the flag was taken back, so it is not
  trusted for these privileged actions: it only tells the web app whether to show the admin screen and its link. The cost is one
  primary-key read per admin request. In the other direction, a flag granted after sign-in counts at once.
- An Owner cannot change the plan of their own organization: the plan change needs the flag, not a role.
- There is no endpoint that grants or takes back the flag, also not for platform admins. docs/operations.md describes how.
- An architecture test checks that exactly these routes carry the policy, that none of them accepts keys and that no other
  route uses it.

## API keys

A key (`Authorization: Bearer pgr_…` or `X-Api-Key: pgr_…`) acts in its own organization only and never as a member: it has no
role, only scopes. The allow-list below is the complete list; an architecture test fails when an endpoint is added to it or
loses its scope (ADR 0018).

| Endpoint (below `/api/v1/organizations/{orgId}`) | Scope |
|---|---|
| `GET /monitors`, `GET /monitors/{id}` | `monitors:read` |
| `POST /monitors`, `PATCH /monitors/{id}`, `DELETE /monitors/{id}` | `monitors:write` |
| `POST /monitors/{id}/pause`, `/resume`, `/check-now` | `monitors:write` |
| `GET /monitors/{id}/results`, `/stats`, `/chart`, `GET /chart-summary` | `results:read` |
| `GET /incidents`, `GET /incidents/{id}` | `incidents:read` |

Never with a key, whatever its scopes: the account (`/auth/*`), organizations, members, invitations, API key management,
plans and limits, alert channels and their secrets (also the channels of a monitor), status page management, and the
request runner with its history (`/requests/*`, ADR 0023). On these a
key is refused before anything is looked up: `401 api_key_not_accepted`.

| Situation | Answer |
|---|---|
| Unknown, malformed, revoked or expired key, wrong secret | `401 invalid_api_key` (the same for every reason) |
| Endpoint outside the allow-list | `401 api_key_not_accepted` |
| Endpoint in the allow-list, scope missing | `403 insufficient_scope` |
| Route of another organization, or an id of another organization | `404`, exactly like a missing organization or row |
| Too many requests (per key, or all keys of the organization together) | `429 rate_limited` (ADR 0019) |

Scopes do not include each other: `monitors:write` does not read. A request with a key is authenticated only by the key; an
access token in the same request adds nothing.
