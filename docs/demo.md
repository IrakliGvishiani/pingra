# Demo

Three short demos against the local stack. Start it as in the [README](../README.md#run-it) (with `dotnet run` or everything in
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
