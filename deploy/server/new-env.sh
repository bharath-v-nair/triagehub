#!/usr/bin/env bash
# Writes deploy/server/.env with new random passwords. Usage: deploy/server/new-env.sh <server name>
# It never overwrites: the database keeps the passwords it was made with.
set -euo pipefail
cd "$(dirname "$0")"
name="${1:?usage: new-env.sh <server name, such as triage.example.org>}"
[[ ! -e .env ]] || { echo ".env is there already: change it by hand" >&2; exit 1; }
secret() { openssl rand -hex 24; }
umask 077
cat > .env <<EOF
# Settings of this server. Secret: only root reads it. Keep a copy in the password safe, not on this machine.
SERVER_NAME=$name
# The certificate (docs/server-guide.md, step 3): files of your organisation, or an email address for a public name.
TLS=/certs/server.crt /certs/server.key

POSTGRES_PASSWORD=$(secret)
TRIAGEHUB_OWNER_PASSWORD=$(secret)
TRIAGEHUB_APP_PASSWORD=$(secret)
TRIAGEHUB_SYSTEM_PASSWORD=$(secret)
TRIAGEHUB_ANALYST_PASSWORD=$(secret)

# Backups (step 4). The passphrase opens them: without it no backup can be read.
BACKUP_PASSPHRASE=$(secret)
BACKUP_PATH=/mnt/triagehub-backup
EOF
echo "Wrote $(pwd)/.env"
