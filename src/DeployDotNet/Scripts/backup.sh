# Installed as /usr/local/lib/deploydotnet/backup.sh and run by dd-backup.timer and by the tool.
# Usage: backup.sh run | list | verify [snapshot] | restore <site> <snapshot> | check-access
# Configuration (root, 0600): /etc/deploydotnet/secrets/backup.env

CONFIG=/etc/deploydotnet/secrets/backup.env
SITES_DIR=/etc/deploydotnet/sites
ENV_DIR=/etc/deploydotnet/env
WORK=/var/lib/deploydotnet-backup
STAGING="$WORK/staging"
TAG=deploydotnet
umask 077

[ -f "$CONFIG" ] || die "Backups are not configured."
# Values are single-quoted by the tool: sourcing them expands nothing.
set -a
# shellcheck disable=SC1090
. "$CONFIG"
set +a
export RESTIC_CACHE_DIR="$WORK/cache"
RESTIC_OPTS=()
case "$RESTIC_REPOSITORY" in
  sftp:*) RESTIC_OPTS=(-o "sftp.args=-i /etc/deploydotnet/secrets/backup_ed25519 -p ${SFTP_PORT:-22} -o BatchMode=yes -o StrictHostKeyChecking=accept-new") ;;
esac
repo() { restic ${RESTIC_OPTS[@]+"${RESTIC_OPTS[@]}"} "$@"; }

install -d -m 0700 "$WORK"
exec 9>"$WORK/lock"
flock -n 9 || die "Another backup or restore is running."

field() { jq -r --arg k "$1" '.[$k] // ""' "$2"; }
manifest() { printf '%s/%s.json' "$SITES_DIR" "$1"; }
psql_admin() { runuser -u postgres -- psql -v ON_ERROR_STOP=1 -tAq "$@"; }

# Writes the dump of a database to standard output.
dump_database() {
  case "$1" in
    PostgreSql) runuser -u postgres -- pg_dump -Fc "$2" ;;
    MariaDb) mariadb-dump --single-transaction --quick --routines --triggers --events "$2" ;;
    *) warn "Backups of $1 databases are not supported."; return 1 ;;
  esac
}

dump_file() {   # <kind> <database> <folder>
  case "$1" in
    PostgreSql) printf '%s/%s.pgdump' "$3" "$2" ;;
    *) printf '%s/%s.sql' "$3" "$2" ;;
  esac
}

cmd_init() {
  if repo cat config >/dev/null 2>&1; then
    log "The backup repository already exists and the password opens it"
  else
    log "Creating the backup repository"
    repo init
  fi
}

# Used by the EXIT traps, which run outside the functions: not local.
target="" temp="" units=()

cmd_run() {
  local failed=0 manifest_file kind name file paths=()
  declare -A dumped=()
  rm -rf -- "$STAGING"
  install -d -m 0700 "$STAGING"
  trap 'rm -rf -- "$STAGING"' EXIT
  cmd_init

  for manifest_file in "$SITES_DIR"/*.json; do
    [ -f "$manifest_file" ] || continue
    kind="$(field database "$manifest_file")"
    name="$(field databaseName "$manifest_file")"
    if [ "$kind" != None ] && [ -n "$kind" ] && [ -n "$name" ] && [ -z "${dumped[$kind/$name]:-}" ]; then
      dumped[$kind/$name]=1
      log "Dumping the database ${name} (${kind})"
      file="$(dump_file "$kind" "$name" "$STAGING")"
      if ! dump_database "$kind" "$name" >"$file"; then
        warn "The database ${name} was NOT backed up."
        rm -f -- "$file"
        failed=1
      fi
    fi
  done

  # Dumps, site descriptions with their secrets (APP_KEY included), uploaded files and data of the sites.
  paths=("$STAGING" /etc/deploydotnet)
  for manifest_file in /var/www/*/shared /var/lib/deploydotnet; do
    [ -d "$manifest_file" ] && paths+=("$manifest_file")
  done
  log "Sending the backup"
  if ! repo backup --tag "$TAG" --exclude '/var/www/*/shared/storage/framework' --exclude '/var/www/*/shared/storage/logs' "${paths[@]}"; then
    warn "restic reported errors: the backup is missing or incomplete."
    failed=1
  fi

  if [ "$failed" = 0 ]; then
    log "Removing old backups"
    repo forget --tag "$TAG" --group-by host,tags --prune \
      --keep-daily "${KEEP_DAILY:-7}" --keep-weekly "${KEEP_WEEKLY:-4}" --keep-monthly "${KEEP_MONTHLY:-6}" || failed=1
  fi

  if [ "$failed" != 0 ]; then
    echo "$(date -u +%FT%TZ) FAILED" >"$WORK/last-run"
    die "The backup did not complete."
  fi
  echo "$(date -u +%FT%TZ) OK" >"$WORK/last-run"
  if [ -n "${PING_URL:-}" ]; then
    curl -fsS -m 20 --retry 3 -o /dev/null "$PING_URL" || warn "The ping to the monitoring service failed."
  fi
  log "Backup completed"
}

cmd_list() {
  echo "Last run: $(cat "$WORK/last-run" 2>/dev/null || echo never)"
  repo snapshots --tag "$TAG" --compact
}

# Restores the latest (or given) backup aside and loads each database into a throwaway one.
# Nothing the sites use is touched.
cmd_verify() {
  local snapshot="${1:-latest}" file name count failed=0 loaded=0
  target="$(mktemp -d "$WORK/verify.XXXXXX")"
  temp="dd_verify_$$"
  trap 'rm -rf -- "$target"; runuser -u postgres -- dropdb --if-exists "$temp" >/dev/null 2>&1 || true; mariadb -e "DROP DATABASE IF EXISTS $temp" >/dev/null 2>&1 || true' EXIT

  log "Checking the repository (reads back a tenth of the data)"
  repo check --read-data-subset=10% || failed=1

  log "Restoring the database dumps of snapshot ${snapshot}"
  repo restore "$snapshot" --tag "$TAG" --target "$target" --include "$STAGING"
  for file in "$target$STAGING"/*; do
    [ -f "$file" ] || continue
    loaded=$((loaded + 1))
    name="$(basename "$file")"
    log "Loading ${name} into a temporary database"
    case "$file" in
      *.pgdump)
        runuser -u postgres -- dropdb --if-exists "$temp"
        runuser -u postgres -- createdb "$temp"
        if runuser -u postgres -- pg_restore --exit-on-error -d "$temp" <"$file"; then
          count="$(psql_admin -d "$temp" -c "SELECT count(*) FROM information_schema.tables WHERE table_schema NOT IN ('pg_catalog','information_schema')")"
          echo "${name}: OK, ${count} tables"
        else warn "${name} could not be loaded."; failed=1; fi
        runuser -u postgres -- dropdb "$temp"
        ;;
      *.sql)
        mariadb -e "DROP DATABASE IF EXISTS $temp; CREATE DATABASE $temp"
        if mariadb "$temp" <"$file"; then
          count="$(mariadb -N -e "SELECT count(*) FROM information_schema.tables WHERE table_schema='$temp'")"
          echo "${name}: OK, ${count} tables"
        else warn "${name} could not be loaded."; failed=1; fi
        mariadb -e "DROP DATABASE $temp"
        ;;
    esac
  done
  [ "$loaded" -gt 0 ] || echo "The backup holds no database dumps."

  log "Files in the backup, per site"
  repo ls --recursive "$snapshot" --tag "$TAG" /var/www | awk -F/ '$5=="shared" && NF>5 {n[$4]++} END {for (s in n) printf "%s: %d files and folders\n", s, n[s]}'

  [ "$failed" = 0 ] || die "Verification failed."
  log "Verification passed"
}

# Puts a site's database and uploaded files back as they were in a backup. The site must exist on
# this server (the same one, or recreated from an export file).
cmd_restore() {
  local site="$1" snapshot="$2" manifest_file kind name user owner file safety sharers=() s key line value changed_key=0
  manifest_file="$(manifest "$site")"
  [ -f "$manifest_file" ] || die "There is no site named ${site} on this server."
  owner="$(field sharesWith "$manifest_file")"
  [ -z "$owner" ] || die "${site} uses the data of ${owner}: restore ${owner} instead."
  kind="$(field database "$manifest_file")"
  name="$(field databaseName "$manifest_file")"
  user="dd-${site}"

  target="$(mktemp -d "$WORK/restore.XXXXXX")"
  trap 'rm -rf -- "$target"' EXIT
  log "Reading the backup ${snapshot}"
  local include=(--include "/var/www/${site}/shared" --include "$ENV_DIR")
  file=""
  if [ -n "$name" ] && [ "$kind" != None ]; then
    file="$(dump_file "$kind" "$name" "$STAGING")"
    include+=(--include "$file")
  fi
  repo restore "$snapshot" --tag "$TAG" --target "$target" "${include[@]}"
  [ -d "$target/var/www/${site}/shared" ] || die "The backup holds no files of ${site}."
  [ -z "$file" ] || [ -s "$target$file" ] || die "The backup holds no dump of the database ${name}."

  # The site and the ones that share its data are stopped, so nothing writes while data is replaced.
  sharers=("$site")
  for s in "$SITES_DIR"/*.json; do
    [ "$(field sharesWith "$s")" = "$site" ] && sharers+=("$(field name "$s")")
  done
  for s in "${sharers[@]}"; do
    while read -r line; do [ -n "$line" ] && units+=("$line"); done < <(
      systemctl list-units --type=service --state=active --plain --no-legend --full "dd-${s}.service" "dd-${s}.*" 2>/dev/null | awk '{print $1}')
  done

  if [ -n "$file" ]; then
    install -d -m 0700 "$WORK/before-restore"
    safety="$WORK/before-restore/$(date -u +%Y%m%d%H%M%S)-$(basename "$file")"
    log "Saving the current database to ${safety}"
    dump_database "$kind" "$name" >"$safety" || die "The current database could not be saved: nothing was changed."
  fi

  if [ "${#units[@]}" -gt 0 ]; then
    log "Stopping ${units[*]}"
    systemctl stop "${units[@]}"
    trap 'rm -rf -- "$target"; systemctl start "${units[@]}" || true' EXIT
  fi

  if [ -n "$file" ]; then
    log "Restoring the database ${name}"
    case "$kind" in
      PostgreSql)
        local db_user
        db_user="$(field databaseUser "$manifest_file")"
        runuser -u postgres -- dropdb --force --if-exists "$name"
        runuser -u postgres -- createdb -O "$db_user" "$name"
        runuser -u postgres -- pg_restore --exit-on-error -d "$name" <"$target$file" \
          || die "Restoring the database failed. The previous one is in ${safety}."
        ;;
      MariaDb)
        mariadb -e "DROP DATABASE IF EXISTS \`$name\`; CREATE DATABASE \`$name\` CHARACTER SET utf8mb4 COLLATE utf8mb4_unicode_ci"
        mariadb "$name" <"$target$file" || die "Restoring the database failed. The previous one is in ${safety}."
        ;;
    esac
  fi

  # Files added after the backup are left where they are; the ones in the backup are put back.
  log "Restoring the files"
  rsync -a --chown="${user}:${user}" "$target/var/www/${site}/shared/" "/var/www/${site}/shared/"

  # Data encrypted by a Laravel app is readable only with the key it was written with.
  for s in "${sharers[@]}"; do
    for key in APP_KEY APP_PREVIOUS_KEYS; do
      line="$(grep "^${key}=" "$target$ENV_DIR/${s}.env" 2>/dev/null || true)"
      [ -n "$line" ] && [ -f "$ENV_DIR/${s}.env" ] || continue
      grep -qxF -- "$line" "$ENV_DIR/${s}.env" && continue
      value="$(grep -v "^${key}=" "$ENV_DIR/${s}.env" || true)"
      printf '%s\n%s\n' "$value" "$line" >"$ENV_DIR/${s}.env"
      changed_key=1
    done
  done

  log "Restore completed"
  [ "$changed_key" = 0 ] || warn "The encryption key of the backup was put back: deploy ${sharers[*]} now."
}

case "${1:-}" in
  init) cmd_init ;;
  run) cmd_run ;;
  list) cmd_list ;;
  verify) cmd_verify "${2:-latest}" ;;
  restore) [ $# -eq 3 ] || die "Usage: backup.sh restore <site> <snapshot>"; cmd_restore "$2" "$3" ;;
  *) die "Usage: backup.sh init | run | list | verify [snapshot] | restore <site> <snapshot>" ;;
esac
