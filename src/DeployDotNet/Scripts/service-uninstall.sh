# Variables: SERVICE (PostgreSql|MariaDb|SqlServer|Redis), DELETE_DATA (1/0)
# With DELETE_DATA=0 packages are removed but data and configuration stay on disk,
# so reinstalling the same version finds the databases again.

SECRETS_DIR=/etc/deploydotnet/secrets

installed_pkgs() { # glob...
  { dpkg-query -W -f='${Package} ${Status}\n' "$@" 2>/dev/null || true; } | awk '$NF=="installed" || $NF=="config-files"{print $1}' | sort -u
}

remove_pkgs() {
  [ "$#" -gt 0 ] || return 0
  if [ "$DELETE_DATA" = "1" ]; then apt-get purge -y "$@"; else apt-get remove -y "$@"; fi
}

case "$SERVICE" in
  PostgreSql)
    systemctl stop postgresql 2>/dev/null || true
    mapfile -t pkgs < <(installed_pkgs 'postgresql*')
    remove_pkgs "${pkgs[@]}"
    rm -f /etc/apt/sources.list.d/pgdg.sources /etc/apt/sources.list.d/pgdg.list
    if [ "$DELETE_DATA" = "1" ]; then rm -rf /var/lib/postgresql /etc/postgresql /var/log/postgresql; fi
    ;;

  MariaDb)
    systemctl stop mariadb 2>/dev/null || true
    mapfile -t pkgs < <(installed_pkgs 'mariadb-server*' 'mariadb-client*' 'mariadb-plugin-*' 'mariadb-backup' 'galera-*')
    # mariadb-common/libmariadb3 may serve other software (e.g. PHP): autoremove drops them if unused.
    remove_pkgs "${pkgs[@]}"
    rm -f /etc/apt/sources.list.d/mariadb.sources /etc/apt/keyrings/mariadb-keyring.gpg \
          /etc/mysql/mariadb.conf.d/99-deploydotnet.cnf
    # /etc/mysql is shared with mariadb-common/mysql-common (client libraries): never rm -rf it,
    # purging the packages removes their own configuration files.
    if [ "$DELETE_DATA" = "1" ]; then
      rm -rf /var/lib/mysql /var/log/mysql
      rm -f /etc/mysql/debian.cnf   # written by the server postinst, owned by no package
      rmdir /etc/mysql/mariadb.conf.d /etc/mysql/conf.d /etc/mysql 2>/dev/null || true
    fi
    ;;

  SqlServer)
    systemctl stop mssql-server 2>/dev/null || true
    mapfile -t pkgs < <(installed_pkgs 'mssql-server' 'mssql-tools18' 'msodbcsql18')
    ACCEPT_EULA=Y remove_pkgs "${pkgs[@]}"
    rm -f /etc/apt/sources.list.d/mssql-server.sources /etc/apt/sources.list.d/mssql-tools.sources \
          /etc/apt/preferences.d/deploydotnet-mssql
    # The keyring goes too, unless another Microsoft repository still uses it.
    grep -rqs 'microsoft-prod.gpg' /etc/apt/sources.list.d/ || rm -f /etc/apt/keyrings/microsoft-prod.gpg
    if [ "$DELETE_DATA" = "1" ]; then
      rm -rf /var/opt/mssql /opt/mssql
      rm -f "$SECRETS_DIR/sqlserver.env"
    fi
    ;;

  Redis)
    systemctl stop redis-server 2>/dev/null || true
    mapfile -t pkgs < <(installed_pkgs 'redis' 'redis-server' 'redis-tools')
    remove_pkgs "${pkgs[@]}"
    rm -f /etc/apt/sources.list.d/redis.sources /etc/apt/keyrings/redis-archive-keyring.gpg
    if [ "$DELETE_DATA" = "1" ]; then
      rm -rf /var/lib/redis /etc/redis /var/log/redis
      rm -f "$SECRETS_DIR/redis.env"
    fi
    ;;

  *) die "Servizio non supportato: $SERVICE" ;;
esac

if [ "$DELETE_DATA" = "1" ]; then apt-get autoremove --purge -y; else apt-get autoremove -y; fi
if [ "$DELETE_DATA" = "1" ]; then
  # Packages left in config-files state (removed earlier, or by autoremove) lose their conffiles
  # too, so dpkg never finds "deleted" configuration on a later reinstall.
  mapfile -t leftovers < <(dpkg-query -W -f='${Package} ${Status}\n' 2>/dev/null \
    | awk '$NF=="config-files"{print $1}' \
    | grep -E '^(postgresql|mariadb|galera|mysql-common|mssql|msodbcsql|redis)' || true)
  if [ "${#leftovers[@]}" -gt 0 ]; then apt-get purge -y "${leftovers[@]}"; fi
fi
apt-get update -y >/dev/null 2>&1 || true
log "${SERVICE} disinstallato$([ "$DELETE_DATA" = "1" ] && echo ' (dati eliminati)' || echo ' (dati conservati)')"
