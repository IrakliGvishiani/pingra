#!/usr/bin/env bash
# Starts the compose "app" profile in Production mode with throwaway keys and checks that it works, and that API and
# Worker refuse to start with a placeholder key. Used by CI (app-profile-smoke), and can be run locally.
#
# Everything happens in a compose project of its own with its own ports and volumes, which are deleted at the end.
# The project "pingra" of local development is not touched, and .env is not read.

set -euo pipefail
cd "$(dirname "${BASH_SOURCE[0]}")/.."

export COMPOSE_PROJECT_NAME=pingra-smoke
export COMPOSE_DISABLE_ENV_FILE=1
export POSTGRES_PORT=15433 REDIS_PORT=16380 MAILPIT_SMTP_PORT=11025 MAILPIT_UI_PORT=18025 API_PORT=15080 DEMO_TARGET_PORT=15090
export API_ENVIRONMENT=Production WORKER_ENVIRONMENT=Production

# Made for this run, only kept in the memory of this process and its containers.
POSTGRES_PASSWORD=$(openssl rand -hex 24)
PINGRA_APP_DB_PASSWORD=$(openssl rand -hex 24) # the login of the API and the Worker (ADR 0020)
JWT_SIGNING_KEY=$(openssl rand -hex 32)
Secrets__Encryption__Keys__k1=$(openssl rand -base64 32)
export POSTGRES_PASSWORD PINGRA_APP_DB_PASSWORD JWT_SIGNING_KEY Secrets__Encryption__Keys__k1
export Secrets__Encryption__ActiveKeyId=k1
if [ -n "${GITHUB_ACTIONS:-}" ]; then
  for value in "$POSTGRES_PASSWORD" "$PINGRA_APP_DB_PASSWORD" "$JWT_SIGNING_KEY" "$Secrets__Encryption__Keys__k1"; do echo "::add-mask::$value"; done
fi

compose() { docker compose --profile app "$@"; }

finish() {
  local rc=$?
  trap - EXIT
  if [ "$rc" -ne 0 ]; then
    echo "FAILED (exit code $rc), logs of the containers:"
    compose ps --all || true
    compose logs --no-color --timestamps || true
  fi
  compose down --volumes --remove-orphans --timeout 45 || rc=1
  exit "$rc"
}
trap finish EXIT
trap 'exit 130' INT TERM

fail() { echo "FAILED: $1"; exit 1; }

# wait_for <what> <seconds> <command...>
wait_for() {
  local what=$1 end=$((SECONDS + $2))
  shift 2
  until "$@"; do
    [ "$SECONDS" -lt "$end" ] || fail "$what"
    sleep 2
  done
  echo "ok  $what"
}

api_is_ready() { curl --silent --fail --output /dev/null --max-time 5 "http://127.0.0.1:$API_PORT/health/ready"; }

# Read completely before searching: with pipefail, grep -q would break the pipe and look like a failure.
worker_logged() { [[ "$(compose logs --no-color worker 2>/dev/null)" == *"$1"* ]]; }

compose up -d --build

wait_for "the API is ready (PostgreSQL and Redis are reachable)" 120 api_is_ready
# Outside Development the logs are JSON (ADR 0022), where the message renders the name in quotes; the property is exact.
wait_for "the Worker runs in Production" 60 worker_logged '"EnvName":"Production"'
wait_for "the Worker has started its loops" 90 worker_logged "CheckRunner started"

swagger=$(curl --silent --output /dev/null --write-out '%{http_code}' --max-time 5 "http://127.0.0.1:$API_PORT/swagger/index.html")
[ "$swagger" = 404 ] || fail "the API does not run in Production (swagger answered $swagger)"
echo "ok  the API runs in Production (no Swagger)"

# A real check: an account, an organization and a monitor for the demo target, through the API. The Free plan is enough,
# a new monitor is due at once and more checks are requested.
API="http://127.0.0.1:$API_PORT/api/v1"
USER_EMAIL="smoke-$(openssl rand -hex 6)@example.com"
USER_PASS="Aa1-$(openssl rand -hex 12)"

# call <method> <path> [json]: prints the answer, fails on an error status. Token and body go through stdin, so they are
# not on the command line.
TOKEN=''
call() {
  local body=${3:-}
  body=${body//\\/\\\\}
  body=${body//\"/\\\"}
  {
    printf 'header = "Authorization: Bearer %s"\n' "$TOKEN"
    printf 'header = "Content-Type: application/json"\n'
    [ -z "$body" ] || printf 'data-binary = "%s"\n' "$body"
  } | curl --silent --show-error --fail-with-body --max-time 10 --request "$1" --config - "$API$2"
}

# field <name>: the first string with this name in the JSON on stdin.
field() { sed -n "s/.*\"$1\":\"\([^\"]*\)\".*/\1/p" | head -n 1; }

confirm_token() {
  local id
  id=$(curl --silent --fail "http://127.0.0.1:$MAILPIT_UI_PORT/api/v1/search?query=to:$USER_EMAIL" | field ID) || return 1
  [ -n "$id" ] || return 1
  MAIL_TOKEN=$(curl --silent --fail "http://127.0.0.1:$MAILPIT_UI_PORT/api/v1/message/$id" \
    | sed -n 's/.*confirm-email#token=\([A-Za-z0-9_-]*\).*/\1/p' | head -n 1)
  [ -n "$MAIL_TOKEN" ]
}

call POST /auth/register "{\"email\":\"$USER_EMAIL\",\"password\":\"$USER_PASS\",\"displayName\":\"Smoke\"}" > /dev/null
MAIL_TOKEN=''
wait_for "the confirmation email arrived" 60 confirm_token
call POST /auth/confirm-email "{\"token\":\"$MAIL_TOKEN\"}" > /dev/null
TOKEN=$(call POST /auth/login "{\"email\":\"$USER_EMAIL\",\"password\":\"$USER_PASS\"}" | field accessToken)
[ -n "$TOKEN" ] || fail "sign-in"
ORG=$(call POST /organizations "{\"name\":\"Smoke\",\"slug\":\"smoke-$(openssl rand -hex 4)\"}" | field id)
MONITOR=$(call POST "/organizations/$ORG/monitors" \
  '{"name":"Demo","url":"http://demo-target:8080/ok","intervalSeconds":300,"failureThreshold":1,"recoveryThreshold":1}' | field id)
[ -n "$MONITOR" ] || fail "creating a monitor"
echo "ok  an account, an organization and a monitor"

monitor_is() { [[ "$(call GET "/organizations/$ORG/monitors/$MONITOR" | field state)" == "$1" ]]; }
newest_result_has() { [[ "$(call GET "/organizations/$ORG/monitors/$MONITOR/results?pageSize=1")" == *"$1"* ]]; }
check_now() { sleep 11; call POST "/organizations/$ORG/monitors/$MONITOR/check-now" > /dev/null; }

wait_for "a real check of the demo target succeeded" 60 newest_result_has '"success":true'
monitor_is Up || fail "the monitor is not Up"
curl --silent --fail --request POST --output /dev/null "http://127.0.0.1:$DEMO_TARGET_PORT/control/fail"
check_now
wait_for "the failing demo target takes the monitor down" 60 monitor_is Down
newest_result_has '"statusCode":503' || fail "the result does not contain status 503"
curl --silent --fail --request POST --output /dev/null "http://127.0.0.1:$DEMO_TARGET_PORT/control/recover"
check_now
wait_for "the recovered demo target brings it back up" 60 monitor_is Up

# A valid key by its form (32 bytes), but with the marker of a placeholder. Nothing else differs from the run above.
placeholder=$(printf 'placeholder_change_me_32_bytes_!' | openssl base64 -A)
for service in api worker; do
  rc=0
  output=$(timeout --kill-after=10 90 docker compose --profile app run --rm --no-deps -T \
    -e "Secrets__Encryption__Keys__k1=$placeholder" "$service" 2>&1) || rc=$?
  case "$rc" in
    0) fail "$service started with a placeholder key" ;;
    124 | 137) fail "$service kept running with a placeholder key" ;;
  esac
  [[ "$output" == *"Refusing to start in environment Production"*"configured for Secrets:Encryption:Keys:k1."* ]] \
    || fail "$service stopped (exit code $rc), but not because of the placeholder key: $output"
  [[ "$output" != *"$placeholder"* ]] || fail "$service printed the key"
  echo "ok  $service refuses to start with a placeholder key (exit code $rc)"
done

echo "APP PROFILE OK"
