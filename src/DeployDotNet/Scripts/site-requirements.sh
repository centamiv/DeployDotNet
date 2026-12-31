# What the app needs from the server, installed before it is built. Safe to repeat: only what is missing is installed.
# Variables: SYSTEM_PACKAGES PG_EXTENSIONS (space separated) DB_NAME

cd /
updated=0
install_packages() {
  [ "$updated" = "1" ] || apt-get update -y
  updated=1
  apt_install "$@"
}

missing=()
for package in $SYSTEM_PACKAGES; do
  dpkg-query -W -f='${Status}' "$package" 2>/dev/null | grep -q '^install ok installed$' || missing+=("$package")
done
if [ "${#missing[@]}" -gt 0 ]; then
  log "Installing ${missing[*]}"
  install_packages "${missing[@]}"
fi

if [ -n "$PG_EXTENSIONS" ]; then
  command -v psql >/dev/null || die "PostgreSQL is not installed: install it from Services."
  run_sql() { sudo -u postgres psql -X -v ON_ERROR_STOP=1 -tAq -d "$DB_NAME" -c "$1"; }
  # On its own line: inside $(( )) a failure of psql would surface as an arithmetic error.
  version="$(run_sql 'SHOW server_version_num')"
  major=$(( version / 10000 ))
  for extension in $PG_EXTENSIONS; do
    [ -z "$(run_sql "SELECT 1 FROM pg_extension WHERE extname = '${extension}'")" ] || continue
    if [ -z "$(run_sql "SELECT 1 FROM pg_available_extensions WHERE name = '${extension}'")" ]; then
      case "$extension" in
        postgis|postgis_*) package="postgresql-${major}-postgis-3" ;;
        vector) package="postgresql-${major}-pgvector" ;;
        *) die "PostgreSQL has no extension ${extension}: add its package in Manage site > Settings > Ubuntu packages." ;;
      esac
      log "Installing ${package}"
      install_packages "$package"
    fi
    log "PostgreSQL extension ${extension} in ${DB_NAME}"
    run_sql "CREATE EXTENSION IF NOT EXISTS \"${extension}\" CASCADE"
  done
fi
