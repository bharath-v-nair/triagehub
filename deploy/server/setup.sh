#!/usr/bin/env bash
# The two things a new server needs before anybody can use the Setup screen (docs/server-guide.md, step 5):
#   deploy/server/setup.sh hospital S01 "District Hospital"      adds a hospital, with the current triage rules from now on
#   deploy/server/setup.sh admin asha.admin "Asha" S01           adds a central admin, and a code for that person's laptop
# It writes as the system role, in one transaction, with an audit row that names no person as the author. The password, the
# authenticator key and the device code are made here, stored as the app stores them, and shown once.
set -euo pipefail
usage() { sed -n '3,4p' "$0" | sed 's/^# *//' >&2; exit 2; }
th="$(cd "$(dirname "$0")" && pwd)/th"
sql() { "$th" exec -T -e PGOPTIONS='-c app.scope=system' postgres sh -c 'PGPASSWORD="$TRIAGEHUB_SYSTEM_PASSWORD" exec psql -h 127.0.0.1 -U triagehub_system -d triagehub -v ON_ERROR_STOP=1 -qtA -1'; }
q="'"
quote() { printf '%s' "$q${1//$q/$q$q}$q"; } # a value as SQL text; the server runs with standard_conforming_strings

case "${1:-}" in
hospital)
  [[ $# == 3 && "$2" =~ ^S[0-9]{2}$ && -n "$3" ]] || usage
  sql <<SQL
with site as (
  insert into trial.site (id, code, name, is_lead, timezone) values (uuidv7(), $(quote "$2"), $(quote "$3"), false, 'Asia/Kolkata') returning id
), rules as (
  insert into rules.site_rule_rollout (site_id, rule_version_id, effective_from)
  select site.id, v.id, now() from site, (select id from rules.rule_version where status = 'published' order by version_no desc limit 1) v returning site_id
)
insert into audit.audit_log (id, at, site_id, action, entity, entity_id) select uuidv7(), now(), id, 'server_setup.hospital_added', 'trial.site', id::text from site;
SQL
  echo "Added $2 $3" ;;
admin)
  [[ $# == 4 && "$2" =~ ^[a-z0-9.]{3,40}$ && -n "$3" && "$4" =~ ^S[0-9]{2}$ ]] || usage
  letters() { LC_ALL=C tr -dc 'abcdefghjkmnpqrstuvwxyz23456789' < <(openssl rand 2000) | cut -c1-16; }
  password="$(letters | sed -E 's/(.{4})(.{4})(.{4})(.{4})/\1-\2-\3-\4/')"
  key="$(LC_ALL=C tr -dc 'A-Z2-7' < <(openssl rand 4000) | cut -c1-32)"
  code="$(LC_ALL=C tr -dc '0-9' < <(openssl rand 4000) | cut -c1-10)"
  # ASP.NET Core's password format 3: PBKDF2, HMAC-SHA512, 210,000 rounds, 16 bytes of salt, a 32-byte key.
  hash="$(printf '%s' "$password" | "$th" exec -T postgres perl -MDigest::SHA=hmac_sha512 -MMIME::Base64 -e '
    my $p = <STDIN>; open my $r, "<:raw", "/dev/urandom" or die; read($r, my $salt, 16) == 16 or die;
    my $n = 210000; my $u = hmac_sha512($salt . pack("N", 1), $p); my $k = $u;
    for (2 .. $n) { $u = hmac_sha512($u, $p); $k ^= $u }
    print encode_base64(pack("CNNN", 1, 2, $n, 16) . $salt . substr($k, 0, 32), "")')"
  [[ ${#password} == 19 && ${#key} == 32 && ${#code} == 10 && ${#hash} == 84 ]] || { echo "Could not make the secrets" >&2; exit 1; }
  made="$(sql <<SQL
with site as (
  select id from trial.site where code = $(quote "$4")
), person as (
  insert into identity.staff (id, user_name, display_name, is_active, password_hash, totp_secret)
  select uuidv7(), $(quote "$2"), $(quote "$3"), true, $(quote "$hash"), $(quote "$key") from site returning id
), role as (
  insert into identity.staff_role (id, staff_id, role, valid_from) select uuidv7(), id, 'Admin', now() from person
), device as (
  insert into identity.device_enrolment (id, site_id, kind, label, code_hash, expires_at)
  select uuidv7(), id, 'laptop', 'Admin laptop', encode(sha256(convert_to($(quote "$code"), 'UTF8')), 'hex'), now() + interval '15 minutes' from site
), log as (
  insert into audit.audit_log (id, at, action, entity, entity_id) select uuidv7(), now(), 'server_setup.admin_added', 'identity.staff', id::text from person
)
select count(*) from person;
SQL
)"
  [[ "$made" == 1 ]] || { echo "No hospital $4: add it first" >&2; exit 1; }
  cat <<EOF
Added the admin $2. Shown once; put it in the password safe now:
  Password           $password
  Authenticator key  $key   (add it by hand in an authenticator app: time-based, 6 digits)
  Device code        $code   (works once, for 15 minutes)
EOF
  ;;
*) usage ;;
esac
