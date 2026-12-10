# Variables: DB_KIND (PostgreSql|MariaDb) DB_NAME DB_USER DB_PASSWORD
# DB_NAME/DB_USER are validated slugs (no quotes), DB_PASSWORD is alphanumeric.

case "$DB_KIND" in
  PostgreSql)
    command -v psql >/dev/null || { apt-get install -y postgresql; systemctl enable --now postgresql; }
    log "PostgreSQL: ruolo ${DB_USER} e database ${DB_NAME}"
    sudo -u postgres psql -v ON_ERROR_STOP=1 <<SQL
DO \$\$ BEGIN
  IF NOT EXISTS (SELECT FROM pg_roles WHERE rolname = '${DB_USER}') THEN
    CREATE ROLE "${DB_USER}" LOGIN PASSWORD '${DB_PASSWORD}';
  ELSE
    ALTER ROLE "${DB_USER}" WITH LOGIN PASSWORD '${DB_PASSWORD}';
  END IF;
END \$\$;
SQL
    if ! sudo -u postgres psql -tAc "SELECT 1 FROM pg_database WHERE datname='${DB_NAME}'" | grep -q 1; then
      sudo -u postgres createdb -O "$DB_USER" "$DB_NAME"
    fi
    ;;
  MariaDb)
    command -v mariadb >/dev/null || { apt-get install -y mariadb-server; systemctl enable --now mariadb; }
    log "MariaDB: utente ${DB_USER} e database ${DB_NAME}"
    mariadb <<SQL
CREATE DATABASE IF NOT EXISTS \`${DB_NAME}\` CHARACTER SET utf8mb4 COLLATE utf8mb4_unicode_ci;
CREATE USER IF NOT EXISTS '${DB_USER}'@'localhost' IDENTIFIED BY '${DB_PASSWORD}';
ALTER USER '${DB_USER}'@'localhost' IDENTIFIED BY '${DB_PASSWORD}';
GRANT ALL PRIVILEGES ON \`${DB_NAME}\`.* TO '${DB_USER}'@'localhost';
FLUSH PRIVILEGES;
SQL
    ;;
  *) die "DB_KIND non supportato: $DB_KIND" ;;
esac
