#!/usr/bin/env bash
# Backs up one TriageHub database: a pg_dump in custom format plus a manifest (row counts, schema versions, RLS state)
# that restore.sh checks the restored copy against. docs/runbook.md says when to run it and how to use the result.
#   DATABASE_URL   postgresql://user:password@host[:port]/db?sslmode=...  of an ADMIN role (Neon's default role, or the
#                  superuser of a local test server). Not the app roles: forced row-level security would hide rows from them.
#   BACKUP_DIR     where to write (default ./backups)
#   APP_VERSION    version or commit SHA to put in the file name (default: git short SHA, else "unknown")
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

# Write to a temporary name first: a half-written dump must never look like a good backup.
pg_dump --format=custom --no-password --file "$base.dump.partial"
{
  echo "# triagehub backup manifest"
  echo "# format 1 · database $PGDATABASE · version $version · taken $(date -u +%Y-%m-%dT%H:%M:%SZ)"
  table_counts | sed 's/^/rows\t/'
  migration_versions | sed 's/^/migration\t/'
  rls_state | sed 's/^/rls\t/'
} > "$base.manifest"
mv "$base.dump.partial" "$base.dump"

# Prove the file is readable before anyone relies on it.
pg_restore --list "$base.dump" > /dev/null
echo "$base.dump"
