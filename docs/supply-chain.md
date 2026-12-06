# Supply chain

- **Vulnerable dependencies**: `bash scripts/check-dependencies.sh` runs `dotnet list package --vulnerable --include-transitive`
  and `npm audit --audit-level=high` (web). Exit 1 when something is found, 2 when a tool fails. CI workflow `supply-chain.yml`
  runs it on every change and every Monday. Only package names and versions go to nuget.org and registry.npmjs.org.
- **Dependabot** (`.github/dependabot.yml`): weekly grouped updates for NuGet, npm, GitHub Actions, Dockerfiles and Compose;
  security updates at once.
- **CodeQL** (`.github/workflows/codeql.yml`): C# and TypeScript, `security-extended`, no build needed (build-mode none), on every
  change and weekly. Results under Security > Code scanning.
- **Secrets**: `scripts/check-secrets.sh` (pre-commit hook and CI).
- No heavy scans run locally; CI does them.
