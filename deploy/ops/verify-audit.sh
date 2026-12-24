#!/usr/bin/env bash
# Checks that nobody changed the audit log (ADR 0038). Usage:  verify-audit.sh [backup.manifest ...]
#   DATABASE_URL   postgresql://... of an ADMIN role, as for backup.sh
# Without a manifest: every row still has its hash and every link follows the one before it.
# With manifests from earlier backups, kept where the database's administrators cannot write: also that the chain still holds
# the heads recorded then. Only this finds a chain that was cut short or computed again by someone with full rights.
# Exit 0: all fine. Exit 3: no change found, but a manifest had nothing to compare with. Exit 1: changed; follow docs/runbook.md, "The audit log was changed". Reads only; prints ids, never contents.
set -euo pipefail
here="$(cd "$(dirname "${BASH_SOURCE[0]}")" && pwd)"
source "$here/common.sh"
: "${DATABASE_URL:?DATABASE_URL is not set}"
use_database_url "$DATABASE_URL"

fail=0
check_audit || fail=1
for manifest in "$@"; do
  [[ -f "$manifest" ]] || { echo "No such file: $manifest" >&2; exit 2; }
  check_heads "$manifest" || { code=$?; [[ "$fail" == 1 ]] || fail=$code; }
done
exit "$fail"
