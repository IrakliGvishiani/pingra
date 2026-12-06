#!/usr/bin/env bash
# Tests of scripts/check-secrets.sh against throwaway repositories. Usage:
#   bash scripts/test-check-secrets.sh [work-dir]   (default: a new temporary directory, removed at the end)
set -u

script="$(cd "$(dirname "$0")" && pwd)/check-secrets.sh"
work="${1:-$(mktemp -d)}"
repo="$work/secret-check-test-repo"
failed=0

expect() { # expect <exit code> <description> <args...>
  local want="$1" what="$2"; shift 2
  (cd "$repo" && bash "$script" "$@" > /dev/null 2>&1)
  local got=$?
  if [ "$got" -eq "$want" ]; then echo "ok  $what"; else echo "FAILED: $what (exit $got, expected $want)"; failed=1; fi
}

fresh_repo() { # a repository with one clean commit
  rm -rf "$repo" && mkdir -p "$repo"
  git -C "$repo" init -q
  git -C "$repo" config user.email "test@example.com"
  git -C "$repo" config user.name "test"
  git -C "$repo" config commit.gpgsign false
  git -C "$repo" config core.autocrlf false
  echo "hello" > "$repo/a.txt"
  git -C "$repo" add a.txt && git -C "$repo" commit -q -m clean
}

fresh_repo
expect 0 "a clean history passes" --history
expect 2 "an unknown mode is refused" --everything

# A token, assembled so that this file itself does not contain one, committed and removed again.
printf 'token: %s.%s.%s\n' "eyJ""hbGciOiJIUzI1NiJ9" "eyJ""zdWIiOiIxMjM0NTY3ODkwIn0" "c2lnbmF0dXJlLXBhcnQtb25l" > "$repo/b.txt"
git -C "$repo" add b.txt && git -C "$repo" commit -q -m token
git -C "$repo" rm -q b.txt && git -C "$repo" commit -q -m untoken
expect 0 "the current files are clean" --all
expect 1 "a token in an old commit is found" --history

# A .env file that was tracked once, on another branch.
fresh_repo
git -C "$repo" checkout -q -b other
echo "X=1" > "$repo/.env"
git -C "$repo" add -f .env && git -C "$repo" commit -q -m env
git -C "$repo" rm -q .env && git -C "$repo" commit -q -m unenv
git -C "$repo" checkout -q -
expect 0 "the current files are clean" --all
expect 1 "a .env file in an old commit of another branch is found" --history

rm -rf "$repo"
[ -z "${1:-}" ] && rm -rf "$work"
[ "$failed" -eq 0 ] && echo "check-secrets tests: OK" || echo "check-secrets tests: FAILED"
exit "$failed"
