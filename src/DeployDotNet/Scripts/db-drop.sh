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
  *) die "DB_KIND non supportato: $DB_KIND" ;;
esac
