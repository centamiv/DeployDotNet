# Variables: DB_KIND DB_NAME DB_USER

case "$DB_KIND" in
  PostgreSql)
    log "PostgreSQL: drop ${DB_NAME} / ${DB_USER}"
    sudo -u postgres dropdb --if-exists "$DB_NAME"
    sudo -u postgres dropuser --if-exists "$DB_USER"
    ;;
  MariaDb)
    log "MariaDB: drop ${DB_NAME} / ${DB_USER}"
    mariadb -e "DROP DATABASE IF EXISTS \`${DB_NAME}\`; DROP USER IF EXISTS '${DB_USER}'@'localhost';"
    ;;
  SqlServer)
    log "SQL Server: drop ${DB_NAME} / ${DB_USER}"
    SQLCMDPASSWORD="$(sed -n 's/^MSSQL_SA_PASSWORD=//p' /etc/deploydotnet/secrets/sqlserver.env)"
    export SQLCMDPASSWORD
    /opt/mssql-tools18/bin/sqlcmd -S 127.0.0.1 -U sa -C -b <<SQL
IF DB_ID(N'${DB_NAME}') IS NOT NULL
BEGIN
  ALTER DATABASE [${DB_NAME}] SET SINGLE_USER WITH ROLLBACK IMMEDIATE;
  DROP DATABASE [${DB_NAME}];
END
GO
IF EXISTS (SELECT 1 FROM sys.sql_logins WHERE name = N'${DB_USER}') DROP LOGIN [${DB_USER}];
GO
SQL
    ;;
  *) die "DB_KIND non supportato: $DB_KIND" ;;
esac
