#!/usr/bin/env bash
# Pingra secret check.
#
#   scripts/check-secrets.sh            scan files staged for commit (used by the pre-commit hook)
#   scripts/check-secrets.sh --staged   same as above
#   scripts/check-secrets.sh --all      scan every tracked file (used by CI)
#   scripts/check-secrets.sh --history  scan every version of every file in every commit of every branch, and .env paths in them
#
# Exits non-zero when a potential secret is found. Matched values are never printed.
#
# Detects: private keys, JWTs, well-known API key formats, connection-string style
# password assignments, quoted secret assignments in code/JSON, unquoted secret
# assignments in env/YAML style files, and any tracked .env file.
#
# Obvious local placeholders are allowed: values that reference a variable without a
# default, angle-bracket placeholders, or values containing "change_me"/"changeme"/
# "placeholder". A variable reference with a default (shell/compose style) is judged by
# its default value.

set -euo pipefail

mode="${1:---staged}"
case "$mode" in
  --staged|--all|--history) ;;
  *) echo "usage: $0 [--staged|--all|--history]" >&2; exit 2 ;;
esac

cd "$(git rev-parse --show-toplevel)"

status=0

# 1. No .env file may be tracked (the index includes staged additions); with --history, in no commit of any branch.
if [ "$mode" = "--history" ]; then
  tracked_paths="$(git log --all --name-only --format= | sort -u)"
else
  tracked_paths="$(git ls-files)"
fi
env_files="$(printf '%s\n' "$tracked_paths" | grep -E '(^|/)\.env(\.[^/]+)?$' | grep -Ev '(^|/)\.env\.(example|sample|template)$' || true)"
if [ -n "$env_files" ]; then
  echo "secret-check: tracked .env file(s) are not allowed:" >&2
  printf '  %s\n' $env_files >&2
  status=1
fi

# 2. Scan file contents: as they are in the index (what would be committed), or, with --history, every version of a file that
#    any commit of any branch added or changed. Each entry is a revision spec for git show: ":path" or "commit:path".
list_specs() {
  case "$mode" in
    --staged) git diff --cached --name-only --diff-filter=ACMR -z | perl -0 -ne 'chomp; print ":$_\0" if length' ;;
    --all) git ls-files -z | perl -0 -ne 'chomp; print ":$_\0" if length' ;;
    --history)
      git rev-list --all | while read -r commit; do
        git diff-tree --root --no-commit-id --name-only -r --diff-filter=ACMR -z "$commit" \
          | COMMIT="$commit" perl -0 -ne 'chomp; print "$ENV{COMMIT}:$_\0" if length'
      done ;;
  esac
}

if ! list_specs | perl -e '
use strict;
use warnings;

local $/ = "\0";
my @files = map { chomp; $_ } grep { length } <STDIN>;

# Rules that flag on pattern alone.
my @pattern_rules = (
  ["private-key",        qr/-{5}BEGIN[A-Z0-9 ]*PRIVATE KEY-{5}/],
  ["jwt",                qr/\bey[J][A-Za-z0-9_-]{8,}\.ey[J][A-Za-z0-9_-]{8,}\.[A-Za-z0-9_-]{8,}/],
  ["aws-access-key",     qr/\b(?:AKI[A]|ASI[A])[0-9A-Z]{16}\b/],
  ["github-token",       qr/\b(?:gh[pousr]_[A-Za-z0-9]{30,}|github_pa[t]_[A-Za-z0-9_]{30,})/],
  ["slack-token",        qr/\bxox[abprs]-[A-Za-z0-9-]{10,}/],
  ["stripe-key",         qr/\b[sr]k_(?:live|test)_[A-Za-z0-9]{16,}/],
  ["google-api-key",     qr/\bAI[z]a[0-9A-Za-z_-]{35}/],
  ["llm-api-key",        qr/\bs[k]-(?:ant-|proj-)?[A-Za-z0-9_-]{20,}/],
  ["pingra-api-key",     qr/\bpg[r]_[A-Za-z0-9]{4,}_[A-Za-z0-9]{16,}/],
);

my $kw = qr/(?:password|passwd|secret|token|api[_-]?key|access[_-]?key|private[_-]?key)/i;

sub is_placeholder {
  my ($v) = @_;
  $v =~ s/^["\x27]|["\x27]$//g;
  # Variable reference: judge by its default, if any (${VAR:-default} or ${VAR-default}).
  if ($v =~ /^\$\{[A-Za-z_][A-Za-z0-9_]*(?::?-([^}]*))?\}$/) {
    return 1 unless defined $1 && length $1;
    $v = $1;
  }
  elsif ($v =~ /^\$/)                  { return 1; }   # $VAR, ${{ secrets.X }}
  return 1 if $v =~ /^<[^>]*>$/;                         # <your-password>
  return 1 if $v =~ /change[_-]?me|placeholder/i;
  return 1 if $v =~ /^(?:x{3,}|\*{3,}|\.{3,})$/i;
  return 0;
}

sub has_letter_and_digit { my ($v) = @_; return ($v =~ /[A-Za-z]/ && $v =~ /[0-9]/); }

my $found = 0;
for my $spec (@files) {
  my ($rev, $file) = split /:/, $spec, 2;
  my $where = length($rev) ? substr($rev, 0, 12) . ":$file" : $file;
  open(my $fh, "-|", "git", "show", $spec) or next;
  binmode $fh;
  local $/;
  my $content = <$fh>;
  close $fh;
  next unless defined $content;
  next if index(substr($content, 0, 8000), "\0") >= 0;   # binary

  my $envish = ($file =~ m{(?:^|/)\.env(?:\.[^/]+)?$} || $file =~ /\.(?:ya?ml|ini|properties|toml|conf|cfg)$/i);

  my $n = 0;
  for my $line (split /\n/, $content) {
    $n++;
    my @hits;
    for my $r (@pattern_rules) { push @hits, $r->[0] if $line =~ $r->[1]; }

    # Connection string / env style: a password key directly followed by "=" and a value.
    while ($line =~ /(?:password|passwd|pwd)=([^;"\x27\s]+)/gi) {
      push @hits, "password-assignment" unless is_placeholder($1);
    }

    # Quoted secret assignment: key = "value" / "key": "value"
    while ($line =~ /[A-Za-z0-9_.-]*$kw[A-Za-z0-9_.-]*["\x27]?\s*[:=]\s*(["\x27][^"\x27\s]{8,}["\x27])/g) {
      my $v = $1;
      push @hits, "quoted-secret" if !is_placeholder($v) && has_letter_and_digit($v);
    }

    # Unquoted secret assignment in env/YAML style files: KEY: value / KEY=value
    if ($envish && $line =~ /^\s*-?\s*[A-Za-z0-9_.-]*$kw[A-Za-z0-9_.-]*\s*[:=]\s*([^\s"\x27#]{8,})/) {
      my $v = $1;
      push @hits, "unquoted-secret" if !is_placeholder($v) && has_letter_and_digit($v);
    }

    if (@hits) {
      my %seen; my @u = grep { !$seen{$_}++ } @hits;
      print STDERR "secret-check: $where:$n: " . join(", ", @u) . "\n";
      $found = 1;
    }
  }
}
exit($found ? 1 : 0);
'; then
  status=1
fi

if [ "$status" -ne 0 ]; then
  echo "secret-check: FAILED. Remove the secret (use .env, which is git-ignored, or user secrets) and try again." >&2
  exit 1
fi

echo "secret-check: OK ($mode)"
