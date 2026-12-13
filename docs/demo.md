# Demo

Four short demos against the local stack. Start it as in the [README](../README.md#run-it) (with `dotnet run` or everything in
Docker), register an account and confirm it through Mailpit (<http://127.0.0.1:8025>).

## Demo target

> [!WARNING]
> **The control endpoints of DemoTarget are unauthenticated. Never expose DemoTarget publicly.** Anyone who can
> reach it can switch it to failing or keep connections busy with `/slow`. Compose binds it to 127.0.0.1 only.

`Pingra.DemoTarget` is a tiny API with controllable failures for demos and tests. It never calls other hosts.

| Endpoint | Behaviour |
|---|---|
| `GET /ok`, `GET /health` | 200 |
| `GET /slow?ms=1500` | waits, then 200 (0 to 30000 ms) |
| `GET /flaky?rate=0.3` | 500 with the given probability |
| `GET /status/{code}` | answers with that status code (200 to 599) |
| `POST /control/fail` / `POST /control/recover` | switch all endpoints above to 503 and back |
| `GET /control/state` | current switch state |
| `POST /webhook-sink` | receives webhooks: 204 with a valid signature, 401 without (`Sink:Secret`, tolerance 5 minutes) |
| `GET /webhook-sink` | the last 50 received webhooks, the newest first, with `signatureValid` and the answer |
| `POST /control/sink-fail?count=N` | the next N webhooks are answered with 500 (0 ends it) |

## Demo: watch a monitor fail and recover

With `dotnet run` (infrastructure, API, Worker, DemoTarget on port 5090, and `npm start`), or with everything in Docker:

1. Create a monitor with the URL `http://localhost:5090/ok` (in Docker: `http://demo-target:8080/ok`), under Advanced 2 failures
   until down and 2 successes until up. It becomes **Up** within a few seconds.
2. Break the target: `curl -X POST http://localhost:5090/control/fail`
3. Press **Check now** twice, at least ten seconds apart (or wait for the interval). The first failed check changes nothing, the
   second one takes the monitor **Down**. The chart marks both, and the table shows status 503.
4. Repair it: `curl -X POST http://localhost:5090/control/recover`, and check twice again. The monitor is **Up**.

## Demo: an incident from start to end

Works the same with `dotnet run` (DemoTarget is `http://localhost:5090`) and in Docker (for the Worker it is `http://demo-target:8080`).

1. **Plan.** The Free plan has one channel. For two, move your organization to the Pro plan, as a platform admin on `/admin`
   ([docs/operations.md](operations.md#platform-admins)), or directly:
   `docker compose exec postgres psql -U pingra -d pingra -c "UPDATE organizations SET plan_id = (SELECT id FROM plans WHERE name = 'Pro') WHERE slug = '<slug>'"`
2. **Email channel.** Channels, New channel, type Email, your own member address.
3. **Webhook channel.** Type Webhook, URL `http://localhost:5090/webhook-sink` (in Docker `http://demo-target:8080/webhook-sink`). Copy
   the signing secret: it is shown only once.
4. **Give the secret to the receiver** and restart it:
   set the environment variable `Sink__Secret` and start DemoTarget again (PowerShell: `$env:Sink__Secret = "<secret>"`), or in Docker set
   `SINK_SECRET` and run `docker compose --profile app up -d --no-deps demo-target`. With a wrong secret it answers 401, and the message is tried again later.
   Press **Send test**: the channel shows "Delivered", and `curl http://localhost:5090/webhook-sink` shows the message with
   `"signatureValid": true`.
5. **Monitor.** Create one for `http://localhost:5090/ok` (in Docker `http://demo-target:8080/ok`) with 2 failures until down and 2
   successes until up. It becomes Up.
6. **Break it:** `curl -X POST http://localhost:5090/control/fail`. Press Check now twice, ten seconds apart. The monitor shows a red banner with
   a link to the incident, the email is in Mailpit (<http://127.0.0.1:8025>), and the webhook is in the sink.
7. **Make the receiver fail:** `curl -X POST "http://localhost:5090/control/sink-fail?count=2"`
8. **Repair the target:** `curl -X POST http://localhost:5090/control/recover`, and check twice. The incident resolves and the second email arrives. The
   webhook is answered with 500, and the incident page says when it is tried again: after 30 seconds, then after 2 minutes. Then it arrives,
   with the same delivery id and a new signature.

Checks reach private addresses only for `localhost` and `demo-target`, and only in Development. In compose the Worker may reach
`demo-target` and nothing else.

## Demo: run a request, then turn it into a monitor

As an Owner, Admin or Member. With `dotnet run` the API may reach `http://localhost:5090`. In Docker, use
`http://demo-target:8080` instead: the API runs in its own container, and outside Development only `demo-target` may be
private (docs/request-runner.md).

1. Open **Requests**. Keep `GET`, enter `http://localhost:5090/ok`, and press **Send** (or Ctrl+Enter in any field). The
   answer shows `200 OK`, the time and the size. **Body** shows the text, **Headers** the response headers, and **Redirects (0)**
   is empty. The run is at the top of **History**.
2. **A secret.** On **Headers**, press **Add header**, name it `X-Api-Key`, give it any value, and send again. Press the new run in
   **History**: the request is loaded again, and the value of `X-Api-Key` is empty and marked *Not stored in the history*. The
   name says it is a secret, so the value was never stored. **Send** waits until it is typed again. A header with another name is
   stored, unless **Secret** is ticked.
3. **Cancel.** Enter `http://localhost:5090/slow?ms=10000`, send, and press **Cancel** (or Escape) while it says *Sending…*.
4. **A blocked address.** Enter `http://169.254.169.254/` and send. The answer is `blocked_address` with an explanation: metadata
   addresses are blocked for every host, also in Development. `http://localhost:5432/` is `blocked_port`.
5. **Copy as curl.** With the `X-Api-Key` header filled in, press **Copy as curl**. The dialog names the secret values and shows the
   command with `<secret>` in their place. **Copy** copies exactly that; only with *Include the secret values* ticked does the
   clipboard get the real values. The command is for bash, zsh or Git Bash; in PowerShell call `curl.exe` from Git Bash, or use
   the examples below.
6. **Create monitor.** Load the first run (`GET http://localhost:5090/ok`) and press **Create monitor**. The dialog lists what is
   converted (method and URL, headers, secret headers stored encrypted) and what is not (values that the history did not keep).
   Choose a name and an interval and press **Create monitor**. The page links to the monitor, which becomes **Up**. A `PUT` or
   `DELETE` cannot become a monitor, and the dialog says so.
7. **Roles.** A Member sees a delete button only on their own runs. An Owner or Admin sees it on every run, and **Clear
   history**. A Viewer has no **Requests** link.

The same from a terminal. The runner accepts only a signed-in user, never an API key. Bash:

```bash
API=http://localhost:5080/api/v1
TOKEN=$(curl -s "$API/auth/login" -H 'Content-Type: application/json' \
  -d '{"email":"owner@example.com","password":"<your password>"}' | jq -r .accessToken)
ORG=<organization id>

curl -s "$API/organizations/$ORG/requests/run" -H "Authorization: Bearer $TOKEN" -H 'Content-Type: application/json' \
  -d '{"method":"GET","url":"http://localhost:5090/ok"}' | jq .result.statusCode
curl -s "$API/organizations/$ORG/requests/monitor" -H "Authorization: Bearer $TOKEN" -H 'Content-Type: application/json' \
  -d '{"request":{"method":"GET","url":"http://localhost:5090/ok"},"name":"Demo OK","intervalSeconds":300}' | jq .notConverted
```

PowerShell (Windows PowerShell 5.1 and PowerShell 7). `curl.exe`, because `curl` is a different command in Windows
PowerShell. The JSON goes in through standard input (`--data-binary '@-'`), so no quotes inside it have to be escaped. The
password is read from the environment variable `PINGRA_PASSWORD`, which you set yourself:

```powershell
$API = 'http://localhost:5080/api/v1'
$TOKEN = (@{ email = 'owner@example.com'; password = $env:PINGRA_PASSWORD } | ConvertTo-Json |
  curl.exe -s "$API/auth/login" -H 'Content-Type: application/json' --data-binary '@-' | ConvertFrom-Json).accessToken
$ORG = '<organization id>'

@{ method = 'GET'; url = 'http://localhost:5090/ok' } | ConvertTo-Json |
  curl.exe -s "$API/organizations/$ORG/requests/run" -H "Authorization: Bearer $TOKEN" -H 'Content-Type: application/json' --data-binary '@-'
@{ request = @{ method = 'GET'; url = 'http://localhost:5090/ok' }; name = 'Demo OK'; intervalSeconds = 300 } | ConvertTo-Json -Depth 5 |
  curl.exe -s "$API/organizations/$ORG/requests/monitor" -H "Authorization: Bearer $TOKEN" -H 'Content-Type: application/json' --data-binary '@-'
```

An API key is refused with `401 api_key_not_accepted`, whatever its scopes.

## Demo: publish a status page and open it logged out

1. Create a monitor for `http://localhost:5090/ok` (in Docker `http://demo-target:8080/ok`) and wait until it is Up.
2. **Status pages**, **New status page**: address `acme-demo`, a title, tick the monitor and give it a public name such as
   "Website". Save, open it again with **Edit**, and press **Publish**.
3. **Open the public page** opens `http://localhost:4200/status/acme-demo` in a new tab. To see it as a visitor, open the same
   address in a private window: no sign-in, no application menu, and no call to `/api/v1/auth/refresh` in the network tab.
   The page shows "All systems operational", the monitor under its public name and 90 daily bars (hover or focus a bar).
4. Break the target (`curl -X POST http://localhost:5090/control/fail`, then Check now twice). As soon as the incident opens,
   the Worker tells the API cache (in Redis), so the next request gets the new state; a reload of the browser shows "Some systems
   are down" and an ongoing incident at most 30 seconds later (browser cache). Without that signal, for example when Redis was
   down for a moment, the server cache expires after 30 seconds (ADR 0016).
5. The API side: `curl -i http://localhost:5080/api/v1/public/status/acme-demo` shows `Cache-Control: public, max-age=30`, an
   `ETag`, no `Set-Cookie`; the same request with `-H 'If-None-Match: <etag>'` answers `304`.
6. **Unpublish**: the public address answers 404 at once, exactly like `http://localhost:5080/api/v1/public/status/no-such-page`.
