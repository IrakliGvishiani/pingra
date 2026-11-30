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
JWT_SIGNING_KEY=$(openssl rand -hex 32)
Secrets__Encryption__Keys__k1=$(openssl rand -base64 32)
export POSTGRES_PASSWORD JWT_SIGNING_KEY Secrets__Encryption__Keys__k1
export Secrets__Encryption__ActiveKeyId=k1
if [ -n "${GITHUB_ACTIONS:-}" ]; then
  for value in "$POSTGRES_PASSWORD" "$JWT_SIGNING_KEY" "$Secrets__Encryption__Keys__k1"; do echo "::add-mask::$value"; done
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
wait_for "the Worker runs in Production" 60 worker_logged "Hosting environment: Production"
wait_for "the Worker logs a heartbeat" 90 worker_logged "heartbeat from worker"

swagger=$(curl --silent --output /dev/null --write-out '%{http_code}' --max-time 5 "http://127.0.0.1:$API_PORT/swagger/index.html")
[ "$swagger" = 404 ] || fail "the API does not run in Production (swagger answered $swagger)"
echo "ok  the API runs in Production (no Swagger)"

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
