# Variables: SERVICE (PostgreSql|MariaDb|SqlServer|Redis), SVC_VERSION, SECRET (generated
# admin password, used by SqlServer/Redis unless one already exists), MSSQL_PID, MEMORY_MB

# Not sourced: /etc/os-release defines VERSION and friends.
CODENAME="$(. /etc/os-release && echo "$VERSION_CODENAME")"
OS_VERSION="$(. /etc/os-release && echo "$VERSION_ID")"
SECRETS_DIR=/etc/deploydotnet/secrets
install -d -m 0700 "$SECRETS_DIR"
install -d -m 0755 /etc/apt/keyrings

# Downloads a signing key (armored or binary) into a dearmored keyring.
fetch_key() { # url dest
  local tmp; tmp="$(mktemp)"
  curl -fsSL "$1" -o "$tmp"
  if grep -q 'BEGIN PGP' "$tmp"; then gpg --dearmor --yes -o "$2" "$tmp"; else install -m 0644 "$tmp" "$2"; fi
  chmod 0644 "$2"; rm -f "$tmp"
}

# Repositories added by this run are removed again if the run fails, so a bad source
# never leaves apt broken (unattended-upgrades included).
ADDED_SOURCES=()
new_source() { # file: content on stdin
  cat > "$1"; ADDED_SOURCES+=("$1")
}
cleanup_on_failure() {
  local rc=$?
  if [ "$rc" -ne 0 ] && [ "${#ADDED_SOURCES[@]}" -gt 0 ]; then
    warn "Installazione fallita: rimuovo i repository aggiunti (${ADDED_SOURCES[*]})"
    rm -f "${ADDED_SOURCES[@]}"
    apt-get update -y >/dev/null 2>&1 || true
  fi
  exit "$rc"
}
trap cleanup_on_failure EXIT

# Existing secret wins: reinstalling over kept data must keep working credentials.
secret_value() { # file key
  if [ -f "$1" ]; then sed -n "s/^$2=//p" "$1" | head -1; else printf '%s' "$SECRET"; fi
}

apt-get update -y
apt_install --no-install-recommends ca-certificates curl gnupg

case "$SERVICE" in
  PostgreSql)
    other="$(dpkg-query -W -f='${Package} ${Status}\n' 'postgresql-[0-9]*' 2>/dev/null \
      | awk '$NF=="installed"{print $1}' | grep -E '^postgresql-[0-9]+$' | grep -vx "postgresql-${SVC_VERSION}" || true)"
    [ -z "$other" ] || die "È già installato ${other}: disinstallalo prima di passare alla versione ${SVC_VERSION}."
    pkg="postgresql-${SVC_VERSION}"
    if ! apt-cache show "$pkg" >/dev/null 2>&1; then
      log "PostgreSQL ${SVC_VERSION} non è nell'archivio Ubuntu: aggiungo il repository ufficiale PGDG"
      apt_install postgresql-common
      /usr/share/postgresql-common/pgdg/apt.postgresql.org.sh -y
      ADDED_SOURCES+=(/etc/apt/sources.list.d/pgdg.sources /etc/apt/sources.list.d/pgdg.list)
    fi
    apt-cache show "$pkg" >/dev/null 2>&1 || die "PostgreSQL ${SVC_VERSION} non disponibile per Ubuntu ${OS_VERSION}"
    log "Installazione ${pkg}"
    apt_install "$pkg"
    systemctl enable --now postgresql
    sudo -u postgres psql -tAc 'SELECT version()'
    ;;

  MariaDb)
    candidate="$(apt-cache policy mariadb-server | awk '/Candidate:/{print $2}' | sed -E 's/^[0-9]+://')"
    if [ "${candidate#"${SVC_VERSION}".}" = "$candidate" ]; then
      log "MariaDB ${SVC_VERSION} non è nell'archivio Ubuntu: aggiungo il repository ufficiale mariadb.org"
      # MariaDB Foundation mirror network: dlm.mariadb.com redirects to a CDN that refuses IPv6 clients.
      fetch_key https://mariadb.org/mariadb_release_signing_key.pgp /etc/apt/keyrings/mariadb-keyring.gpg
      new_source /etc/apt/sources.list.d/mariadb.sources <<EOF
# Managed by DeployDotNet
Types: deb
URIs: https://deb.mariadb.org/${SVC_VERSION}/ubuntu
Suites: ${CODENAME}
Components: main
Signed-By: /etc/apt/keyrings/mariadb-keyring.gpg
EOF
      apt-get update -y
      candidate="$(apt-cache policy mariadb-server | awk '/Candidate:/{print $2}' | sed -E 's/^[0-9]+://')"
      [ "${candidate#"${SVC_VERSION}".}" != "$candidate" ] || die "MariaDB ${SVC_VERSION} non disponibile per Ubuntu ${OS_VERSION} (trovato: ${candidate:-niente})"
    fi
    log "Installazione MariaDB ${candidate}"
    apt_install mariadb-server mariadb-client
    install -d -m 0755 /etc/mysql/mariadb.conf.d
    cat > /etc/mysql/mariadb.conf.d/99-deploydotnet.cnf <<'EOF'
# Managed by DeployDotNet: database reachable only from this server
[mariadb]
bind-address = 127.0.0.1
EOF
    systemctl enable mariadb
    systemctl restart mariadb
    mariadb -e 'SELECT VERSION()'
    bind="$(mariadb -Nse 'SELECT @@bind_address')"
    [ "$bind" = "127.0.0.1" ] || die "MariaDB ascolta su '${bind}' invece che solo su 127.0.0.1: controlla /etc/mysql/my.cnf (deve includere mariadb.conf.d)."
    ;;

  SqlServer)
    [ "$(dpkg --print-architecture)" = "amd64" ] || die "SQL Server su Linux richiede un server x86-64 (amd64)."
    mem_mb="$(awk '/MemTotal/{print int($2/1024)}' /proc/meminfo)"
    [ "$mem_mb" -ge 1900 ] || die "SQL Server richiede almeno 2 GB di RAM (il server ne ha ${mem_mb} MB)."
    case "$SVC_VERSION" in
      2025) sql_major="17" ;;
      *) die "Versione di SQL Server non supportata: ${SVC_VERSION}" ;;
    esac
    # Microsoft repository for this Ubuntu release: the GA channel if published, otherwise the
    # preview channel (how Microsoft ships support for a new Ubuntu release before certifying it),
    # otherwise the GA packages for 24.04 as a last resort.
    ms=https://packages.microsoft.com/ubuntu
    has_repo() { curl -fsI "${ms}/$1/dists/$2/Release" >/dev/null 2>&1; }
    if has_repo "${OS_VERSION}/mssql-server-${SVC_VERSION}" "$CODENAME"; then
      repo_path="${OS_VERSION}/mssql-server-${SVC_VERSION}"; repo_suite="$CODENAME"
    elif has_repo "${OS_VERSION}/mssql-server-preview" "$CODENAME"; then
      repo_path="${OS_VERSION}/mssql-server-preview"; repo_suite="$CODENAME"
      warn "Su Ubuntu ${OS_VERSION} Microsoft distribuisce SQL Server ${SVC_VERSION} solo nel canale di anteprima (preview): non è ancora una configurazione supportata per la produzione."
    else
      repo_path="24.04/mssql-server-${SVC_VERSION}"; repo_suite="noble"
      warn "Nessun repository Microsoft per Ubuntu ${OS_VERSION}: uso i pacchetti per Ubuntu 24.04 (configurazione non supportata)."
    fi
    log "Repository: ${ms}/${repo_path} (${repo_suite})"
    # Older repositories (mssql-server for 24.04) use the classic key, newer ones (26.04) the 2025 key.
    fetch_key https://packages.microsoft.com/keys/microsoft.asc /tmp/dd-ms-2019.gpg
    fetch_key https://packages.microsoft.com/keys/microsoft-2025.asc /tmp/dd-ms-2025.gpg
    cat /tmp/dd-ms-2019.gpg /tmp/dd-ms-2025.gpg > /etc/apt/keyrings/microsoft-prod.gpg
    chmod 0644 /etc/apt/keyrings/microsoft-prod.gpg; rm -f /tmp/dd-ms-2019.gpg /tmp/dd-ms-2025.gpg
    new_source /etc/apt/sources.list.d/mssql-server.sources <<EOF
# Managed by DeployDotNet
Types: deb
URIs: ${ms}/${repo_path}
Suites: ${repo_suite}
Components: main
Architectures: amd64
Signed-By: /etc/apt/keyrings/microsoft-prod.gpg
EOF
    # Client tools (sqlcmd) from the Microsoft repo for this Ubuntu release, if published.
    tools_os="${OS_VERSION}"; tools_suite="${CODENAME}"
    curl -fsI "https://packages.microsoft.com/ubuntu/${tools_os}/prod/dists/${tools_suite}/Release" >/dev/null 2>&1 \
      || { tools_os="24.04"; tools_suite="noble"; }
    new_source /etc/apt/sources.list.d/mssql-tools.sources <<EOF
# Managed by DeployDotNet
Types: deb
URIs: https://packages.microsoft.com/ubuntu/${tools_os}/prod
Suites: ${tools_suite}
Components: main
Architectures: amd64
Signed-By: /etc/apt/keyrings/microsoft-prod.gpg
EOF
    apt-get update -y
    # The preview channel may also carry the next major version: install the newest build of ours.
    sql_pkg_version="$(apt-cache madison mssql-server | awk '{print $3}' | grep -E "^${sql_major}\." | sort -V | tail -1)"
    [ -n "$sql_pkg_version" ] || die "Nessuna build ${sql_major}.x di SQL Server ${SVC_VERSION} in ${ms}/${repo_path}"
    log "Installazione SQL Server ${SVC_VERSION} (${sql_pkg_version})"
    apt_install "mssql-server=${sql_pkg_version}"
    # Later upgrades stay on the same major version even if the channel moves on.
    cat > /etc/apt/preferences.d/deploydotnet-mssql <<EOF
# Managed by DeployDotNet
Package: mssql-server
Pin: version ${sql_major}.*
Pin-Priority: 900
EOF
    ACCEPT_EULA=Y apt_install mssql-tools18 unixodbc

    sa_file="$SECRETS_DIR/sqlserver.env"
    sa="$(secret_value "$sa_file" MSSQL_SA_PASSWORD)"
    systemctl stop mssql-server || true
    log "Configurazione (edizione: ${MSSQL_PID})"
    # Settings first, then setup, which starts the server itself: restarting it while it is
    # still starting up has been seen to hang the shutdown for the whole stop timeout.
    /opt/mssql/bin/mssql-conf set network.ipaddress 127.0.0.1
    if [ "${MEMORY_MB:-0}" -gt 0 ]; then /opt/mssql/bin/mssql-conf set memory.memorylimitmb "$MEMORY_MB"; fi
    ACCEPT_EULA=Y MSSQL_PID="$MSSQL_PID" MSSQL_SA_PASSWORD="$sa" /opt/mssql/bin/mssql-conf -n setup
    systemctl enable mssql-server
    systemctl is-active --quiet mssql-server || systemctl start mssql-server
    printf 'MSSQL_SA_PASSWORD=%s\n' "$sa" > "$sa_file"; chmod 0600 "$sa_file"

    log "Attendo che SQL Server accetti connessioni"
    export SQLCMDPASSWORD="$sa"
    for _ in $(seq 1 60); do
      if /opt/mssql-tools18/bin/sqlcmd -S 127.0.0.1 -U sa -C -b -l 5 -h -1 -Q 'SET NOCOUNT ON; SELECT @@VERSION' 2>/dev/null; then ok=1; break; fi
      sleep 2
    done
    [ "${ok:-0}" = 1 ] || die "SQL Server non risponde dopo l'installazione (journalctl -u mssql-server)."
    ;;

  Redis)
    case "$SVC_VERSION" in
      ubuntu)
        rm -f /etc/apt/sources.list.d/redis.sources /etc/apt/keyrings/redis-archive-keyring.gpg
        apt-get update -y
        ;;
      redis.io)
        log "Aggiungo il repository ufficiale packages.redis.io"
        fetch_key https://packages.redis.io/gpg /etc/apt/keyrings/redis-archive-keyring.gpg
        new_source /etc/apt/sources.list.d/redis.sources <<EOF
# Managed by DeployDotNet
Types: deb
URIs: https://packages.redis.io/deb
Suites: ${CODENAME}
Components: main
Signed-By: /etc/apt/keyrings/redis-archive-keyring.gpg
EOF
        apt-get update -y
        ;;
      *) die "Origine Redis non valida: ${SVC_VERSION}" ;;
    esac
    log "Installazione Redis $(apt-cache policy redis-server | awk '/Candidate:/{print $2}')"
    apt_install redis-server redis-tools

    pw_file="$SECRETS_DIR/redis.env"
    pw="$(secret_value "$pw_file" REDIS_PASSWORD)"
    conf=/etc/redis/redis.conf
    [ -f "$conf" ] || die "Configurazione Redis non trovata in ${conf}"
    {
      echo "# Managed by DeployDotNet"
      # Both the Ubuntu and the redis.io units are Type=notify; a redis.conf kept from the
      # other source may say otherwise, and this file is included last.
      echo "daemonize no"
      echo "supervised systemd"
      echo "bind 127.0.0.1 -::1"
      echo "protected-mode yes"
      echo "requirepass ${pw}"
      if [ "${MEMORY_MB:-0}" -gt 0 ]; then
        echo "maxmemory ${MEMORY_MB}mb"
        echo "maxmemory-policy allkeys-lru"
      fi
    } > /etc/redis/deploydotnet.conf
    chown root:redis /etc/redis/deploydotnet.conf; chmod 0640 /etc/redis/deploydotnet.conf
    grep -qx 'include /etc/redis/deploydotnet.conf' "$conf" || echo 'include /etc/redis/deploydotnet.conf' >> "$conf"
    printf 'REDIS_PASSWORD=%s\n' "$pw" > "$pw_file"; chmod 0600 "$pw_file"
    systemctl enable redis-server
    systemctl restart redis-server
    REDISCLI_AUTH="$pw" redis-cli -h 127.0.0.1 ping
    ;;

  *) die "Servizio non supportato: $SERVICE" ;;
esac

log "Installazione di ${SERVICE} completata"
