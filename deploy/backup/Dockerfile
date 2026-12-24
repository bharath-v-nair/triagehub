# PostgreSQL as everywhere else, plus pgBackRest (ADR 0047) from the PostgreSQL project's own package source, which the image already uses.
FROM pgvector/pgvector:pg18
RUN apt-get update \
  && apt-get install -y --no-install-recommends pgbackrest jq \
  && rm -rf /var/lib/apt/lists/* \
  && install -d -o postgres -g postgres -m 0750 /var/lib/pgbackrest
COPY deploy/backup/pgbackrest.conf /etc/pgbackrest/pgbackrest.conf
COPY deploy/ops/common.sh /opt/ops/common.sh
COPY --chmod=0755 deploy/backup/schedule.sh deploy/backup/status.sh deploy/backup/restore-to.sh /opt/backup/
