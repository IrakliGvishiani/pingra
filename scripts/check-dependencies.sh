#!/usr/bin/env bash
# Known vulnerabilities in dependencies: NuGet packages (direct and transitive) and npm packages of the web client, at
# severity high or above for npm. Exits 1 when something is found, 2 when a tool fails. Used by CI (job "dependencies").
#
#   bash scripts/check-dependencies.sh            both
#   bash scripts/check-dependencies.sh dotnet     NuGet only
#   bash scripts/check-dependencies.sh npm        npm only
#
# Both tools send the names and versions of the packages to their registries (nuget.org, registry.npmjs.org); nothing else.
set -uo pipefail
cd "$(dirname "$0")/.."
what="${1:-all}"
found=0

if [[ "$what" == all || "$what" == dotnet ]]; then
  report=$(dotnet list Pingra.sln package --vulnerable --include-transitive 2>&1)
  rc=$?
  echo "$report"
  if [[ $rc -ne 0 ]]; then
    echo "check-dependencies: dotnet list package failed (exit code $rc)" >&2
    exit 2
  fi
  if grep -q "has the following vulnerable packages" <<<"$report"; then
    echo "check-dependencies: vulnerable NuGet packages" >&2
    found=1
  fi
fi

if [[ "$what" == all || "$what" == npm ]]; then
  (cd web && npm audit --audit-level=high)
  rc=$?
  if [[ $rc -ne 0 ]]; then
    echo "check-dependencies: npm audit found vulnerabilities of severity high or above (exit code $rc)" >&2
    found=1
  fi
fi

[[ $found -eq 0 ]] && echo "check-dependencies: OK"
exit $found
