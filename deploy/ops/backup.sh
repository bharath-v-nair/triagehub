#!/usr/bin/env bash
# Backs up one TriageHub database: a pg_dump in custom format plus a manifest (row counts, schema versions, RLS state, audit chain heads)
# that restore.sh checks the restored copy against. docs/runbook.md says when to run it and how to use the result.
#   DATABASE_URL   postgresql://user:password@host[:port]/db?sslmode=...  of an ADMIN role (Neon's default role, or the
#                  superuser of a local test server). Not the app roles: forced row-level security would hide rows from them.
#   BACKUP_DIR     where to write (default ./backups)
#   APP_VERSION    version or commit SHA to put in the file name (default: git short SHA, else "unknown")
# Run it on a quiet database (the demo, or a hospital's maintenance window): the manifest is counted right after the dump,
# so rows written in between make restore.sh report a count FAIL for a good dump.
# Writes  <BACKUP_DIR>/triagehub-<UTC time>-<version>.dump  and  .manifest. Prints the file name only, never the URL.
set -euo pipefail
here="$(cd "$(dirname "${BASH_SOURCE[0]}")" && pwd)"
source "$here/common.sh"

: "${DATABASE_URL:?DATABASE_URL is not set}"
use_database_url "$DATABASE_URL"
version="${APP_VERSION:-$(git -C "$here" rev-parse --short HEAD 2>/dev/null || echo unknown)}"
version="${version//[^A-Za-z0-9._-]/_}"
dir="${BACKUP_DIR:-./backups}"
mkdir -p "$dir"
base="$dir/triagehub-$(date -u +%Y%m%dT%H%M%SZ)-$version"

# Write to temporary names first: a half-written or unreadable dump must never look like a good backup.
trap 'rm -f "$base.dump.partial" "$base.manifest.partial"' EXIT
# Taken before the dump, so the dump holds at least these links also while the chain grows.
chain="$(has_audit_chain)"
heads="$(audit_heads)"
pg_dump --format=custom --no-password --file "$base.dump.partial"
# Prove the file is readable before it gets its final name.
pg_restore --list "$base.dump.partial" > /dev/null
{
  echo "# triagehub backup manifest"
  echo "# format 1 · database $PGDATABASE · version $version · taken $(date -u +%Y-%m-%dT%H:%M:%SZ)"
  table_counts | sed 's/^/rows\t/'
  migration_versions | sed 's/^/migration\t/'
  rls_state | sed 's/^/rls\t/'
  [[ "$chain" != "t" ]] || printf 'audit-chain\t%s\n' "$(grep -c . <<< "$heads" || true)"
  [[ -z "$heads" ]] || sed 's/^/audit\t/' <<< "$heads"
} > "$base.manifest.partial"
mv "$base.manifest.partial" "$base.manifest"
mv "$base.dump.partial" "$base.dump"
echo "$base.dump"
