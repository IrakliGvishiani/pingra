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

¹ At least one Owner must remain, otherwise `409 last_owner`.

² Up to the limit of the plan, otherwise `403 plan_limit_reached`. Paused monitors count.

³ Once in ten seconds for each monitor, otherwise `409 check_now_too_soon`. Paused monitors: `409 monitor_paused`.

⁴ Email addresses are masked. The URL of a webhook is masked for everybody, also for Owners.

⁵ Once in ten seconds for each channel, otherwise `409 test_too_soon`. Disabled channels: `409 channel_disabled`.

⁶ A page needs at least one monitor to be published, and a published page cannot lose its last one: `409 status_page_empty`.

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
