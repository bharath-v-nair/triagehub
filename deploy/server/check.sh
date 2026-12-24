#!/usr/bin/env bash
# Is this server healthy? One line per problem and exit 1; otherwise "ok". For the monitoring, every few minutes (docs/server-guide.md).
#   WARN_DISK (80) percent used    WARN_CERT (21) days left on the certificate
set -uo pipefail
th="$(cd "$(dirname "$0")" && pwd)/th"
setting() { sed -n "s/^$1=//p" "$(dirname "$0")/.env" | tail -1; }
name="$(setting SERVER_NAME)"; port="${HTTPS_PORT:-$(setting HTTPS_PORT)}"; port="${port:-443}"
problems=0
bad() { echo "FAIL  $1"; problems=1; }

# Over HTTPS as a tablet does it, but to this machine, so a DNS fault elsewhere is not reported as ours. The certificate has its own check.
curl -sk --max-time 10 --resolve "$name:$port:127.0.0.1" "https://$name:$port/health/ready" | grep -q Healthy || bad "the app or its database does not answer"

running="$("$th" ps -a --format '{{.Service}} {{.State}} {{.Health}}' 2>/dev/null)"
want="postgres api web proxy"
[[ -n "$(setting BACKUP_PASSPHRASE)" ]] && want="$want backup" || bad "backups are off: BACKUP_PASSPHRASE is not set"
for service in $want; do
  line="$(grep "^$service " <<<"$running")"
  [[ "$line" == *" running "* && "$line" != *unhealthy* ]] || bad "$service: ${line#"$service" }"
done

# Asked directly: Docker calls a new backup container "starting" for up to two hours, whatever the backups do.
if [[ "$running" == *"backup running"* ]]; then
  backups="$("$th" exec -T backup /opt/backup/status.sh 2>&1)" || bad "backup: $(tr '\n' ' ' <<<"$backups")"
fi

# The database, the project and the backups can be on different disks.
folders="$(dirname "$0")"$'\n'"$(docker info -f '{{.DockerRootDir}}' 2>/dev/null)"$'\n'"$(setting BACKUP_PATH)"
while read -r folder; do
  [[ -d "$folder" ]] || continue
  used="$(df -P "$folder" | awk 'NR==2 { sub("%", "", $5); print $5 }')"
  [[ "$used" =~ ^[0-9]+$ ]] && (( used < ${WARN_DISK:-80} )) || bad "the disk of $folder is $used% full"
done <<<"$folders"

cert="$(openssl s_client -connect "127.0.0.1:$port" -servername "$name" < /dev/null 2>/dev/null)"
openssl x509 -noout -checkend $(( ${WARN_CERT:-21} * 86400 )) <<<"$cert" > /dev/null 2>&1 || bad "the certificate ends within ${WARN_CERT:-21} days, or cannot be read"
openssl x509 -noout -checkhost "$name" <<<"$cert" 2>/dev/null | grep -q "does match" || bad "the certificate is not for $name"

(( problems == 0 )) && echo "ok"
exit "$problems"
