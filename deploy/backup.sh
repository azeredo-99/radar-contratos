#!/bin/sh
# Daily PostgreSQL backup, kept for 14 days. Elasticsearch needs none: `reindex` rebuilds it
# from PostgreSQL.
#   crontab: 30 3 * * * /opt/radar/deploy/backup.sh >> /var/log/radar-backup.log 2>&1
set -eu
cd "$(dirname "$0")"
mkdir -p backups
file="backups/radar-$(date +%Y%m%d-%H%M).dump"
docker compose -f compose.yml --env-file .env exec -T postgres pg_dump -U radar -d radar -Fc > "$file.part"
mv "$file.part" "$file"
find backups -name 'radar-*.dump' -mtime +14 -delete
echo "$(date -Is) $file $(du -h "$file" | cut -f1)"
