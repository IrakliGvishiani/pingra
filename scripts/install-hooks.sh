#!/usr/bin/env bash
# Installs the local, blocking pre-commit hook that runs the secret check.
# The hook lives in .git/hooks and is not committed.
set -euo pipefail
root="$(git rev-parse --show-toplevel)"
hook="$root/.git/hooks/pre-commit"
cat > "$hook" <<'EOF'
#!/bin/sh
# Installed by scripts/install-hooks.sh: block commits that contain secrets.
exec bash "$(git rev-parse --show-toplevel)/scripts/check-secrets.sh" --staged
EOF
chmod +x "$hook"
echo "Installed pre-commit hook at $hook"
