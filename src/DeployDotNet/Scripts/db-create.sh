# Variables: DB_KIND (PostgreSql|MariaDb|SqlServer) DB_NAME DB_USER DB_PASSWORD
# DB_NAME/DB_USER are validated slugs (no quotes), DB_PASSWORD is alphanumeric.

case "$DB_KIND" in
  PostgreSql)
    command -v psql >/dev/null || die "PostgreSQL is not installed: install it from Services."
    log "PostgreSQL: role ${DB_USER} and database ${DB_NAME}"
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
    command -v mariadb >/dev/null || die "MariaDB is not installed: install it from Services."
    log "MariaDB: user ${DB_USER} and database ${DB_NAME}"
    mariadb <<SQL
CREATE DATABASE IF NOT EXISTS \`${DB_NAME}\` CHARACTER SET utf8mb4 COLLATE utf8mb4_unicode_ci;
CREATE USER IF NOT EXISTS '${DB_USER}'@'localhost' IDENTIFIED BY '${DB_PASSWORD}';
ALTER USER '${DB_USER}'@'localhost' IDENTIFIED BY '${DB_PASSWORD}';
GRANT ALL PRIVILEGES ON \`${DB_NAME}\`.* TO '${DB_USER}'@'localhost';
FLUSH PRIVILEGES;
SQL
    ;;
  SqlServer)
    sqlcmd=/opt/mssql-tools18/bin/sqlcmd
    [ -x "$sqlcmd" ] || die "SQL Server is not installed: install it from Services."
    SQLCMDPASSWORD="$(sed -n 's/^MSSQL_SA_PASSWORD=//p' /etc/deploydotnet/secrets/sqlserver.env)"
    export SQLCMDPASSWORD
    log "SQL Server: login ${DB_USER} and database ${DB_NAME}"
    "$sqlcmd" -S 127.0.0.1 -U sa -C -b <<SQL
IF NOT EXISTS (SELECT 1 FROM sys.sql_logins WHERE name = N'${DB_USER}')
  CREATE LOGIN [${DB_USER}] WITH PASSWORD = N'${DB_PASSWORD}', CHECK_POLICY = ON;
ELSE
  ALTER LOGIN [${DB_USER}] WITH PASSWORD = N'${DB_PASSWORD}';
GO
IF DB_ID(N'${DB_NAME}') IS NULL CREATE DATABASE [${DB_NAME}];
GO
USE [${DB_NAME}];
IF NOT EXISTS (SELECT 1 FROM sys.database_principals WHERE name = N'${DB_USER}')
  CREATE USER [${DB_USER}] FOR LOGIN [${DB_USER}];
ALTER ROLE db_owner ADD MEMBER [${DB_USER}];
GO
SQL
    ;;
  *) die "Unsupported DB_KIND: $DB_KIND" ;;
esac
