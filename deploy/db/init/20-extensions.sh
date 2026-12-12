#!/usr/bin/env bash
# Extensions the migrations need but cannot create: the owner role is not a superuser and pgvector is not a trusted
# extension (ADR 0031). Created in the app database and in template1, so a database made later (tests) has it too.
set -euo pipefail

: "${POSTGRES_DB:?}"
for database in "$POSTGRES_DB" template1; do
  psql -v ON_ERROR_STOP=1 --username "${POSTGRES_USER:-postgres}" --dbname "$database" -q -c 'create extension if not exists vector'
done
