#!/usr/bin/env bash
# Daily backup of both databases qwerty-ops depends on: its own Postgres
# (qwerty_ops, run via docker-compose) and ITFlow's MariaDB (run wherever
# ITFlow already lives — this box or another). Run once a day via cron;
# see crontab.example in this folder.
#
# Retention: every daily backup is kept for 7 days. After that, only the
# Sunday backup of each week survives, for WEEKLY_RETENTION_WEEKS weeks.
# So you always have the last 7 days in full, then one-a-week going back
# further, instead of either keeping everything forever or losing history
# after a week.
#
# Usage:
#   cp .env.example .env   # fill in DB credentials and BACKUP_DIR
#   set -a; source .env; set +a
#   ./scripts/backup.sh
set -euo pipefail

BACKUP_DIR="${BACKUP_DIR:-/var/backups/qwerty-systems}"
WEEKLY_RETENTION_WEEKS="${WEEKLY_RETENTION_WEEKS:-8}"
DATE="$(date +%F)"           # e.g. 2026-12-13
DOW="$(date +%u)"            # 1=Mon .. 7=Sun

PG_DIR="$BACKUP_DIR/postgres"
MARIADB_DIR="$BACKUP_DIR/mariadb"
mkdir -p "$PG_DIR" "$MARIADB_DIR"

log() { echo "[$(date '+%F %T')] $*"; }

# ---------------------------------------------------------- qwerty-ops ----
# Reuses the same connection info qwerty-ops itself uses (DATABASE_URL), or
# falls back to the docker-compose defaults if that's not set.
PG_HOST="${QWERTYOPS_DB_HOST:-127.0.0.1}"
PG_PORT="${QWERTYOPS_DB_PORT:-5433}"
PG_DB="${QWERTYOPS_DB_NAME:-qwerty_ops}"
PG_USER="${QWERTYOPS_DB_USER:-qwerty_ops}"

if [ -z "${QWERTYOPS_DB_PASSWORD:-}" ]; then
  log "QWERTYOPS_DB_PASSWORD not set — skipping Postgres backup"
else
  PG_OUT="$PG_DIR/qwerty-ops-$DATE.sql.gz"
  log "Backing up Postgres ($PG_DB@$PG_HOST:$PG_PORT) -> $PG_OUT"
  PGPASSWORD="$QWERTYOPS_DB_PASSWORD" pg_dump \
    -h "$PG_HOST" -p "$PG_PORT" -U "$PG_USER" -d "$PG_DB" \
    | gzip > "$PG_OUT"
fi

# -------------------------------------------------------------- ITFlow ----
if [ -z "${ITFLOW_DB_PASSWORD:-}" ]; then
  log "ITFLOW_DB_PASSWORD not set — skipping ITFlow (MariaDB) backup"
else
  ITFLOW_OUT="$MARIADB_DIR/itflow-$DATE.sql.gz"
  log "Backing up ITFlow MariaDB ($ITFLOW_DB_NAME@$ITFLOW_DB_HOST:$ITFLOW_DB_PORT) -> $ITFLOW_OUT"
  mariadb-dump --single-transaction --quick \
    -h "${ITFLOW_DB_HOST:-127.0.0.1}" -P "${ITFLOW_DB_PORT:-3306}" \
    -u "${ITFLOW_DB_USER:-itflow}" -p"$ITFLOW_DB_PASSWORD" "${ITFLOW_DB_NAME:-itflow}" \
    | gzip > "$ITFLOW_OUT"
fi

# ----------------------------------------------------------- retention ----
# Delete backups older than 7 days, except Sunday's (dow=7), which we keep
# for WEEKLY_RETENTION_WEEKS * 7 days before it's thinned out too.
prune_dir() {
  local dir="$1"
  find "$dir" -name '*.sql.gz' -mtime +7 | while read -r f; do
    file_date="$(basename "$f" | grep -oE '[0-9]{4}-[0-9]{2}-[0-9]{2}')"
    file_dow="$(date -d "$file_date" +%u 2>/dev/null || echo 0)"
    if [ "$file_dow" = "7" ]; then
      continue  # Sunday backup, handled by the weekly-retention pass below
    fi
    log "Pruning daily backup older than 7 days: $f"
    rm -f "$f"
  done
  find "$dir" -name '*.sql.gz' -mtime "+$((WEEKLY_RETENTION_WEEKS * 7))" | while read -r f; do
    log "Pruning weekly backup older than $WEEKLY_RETENTION_WEEKS weeks: $f"
    rm -f "$f"
  done
}

prune_dir "$PG_DIR"
prune_dir "$MARIADB_DIR"

log "Done. $(find "$BACKUP_DIR" -name '*.sql.gz' | wc -l) backup file(s) retained."
