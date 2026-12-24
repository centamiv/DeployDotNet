# PHP, FrankenPHP, Composer and Node.js for Laravel sites. Variables: PHP_VERSION (e.g. 8.5)
# Running it again updates everything and restarts the Laravel sites.

SERIES="${PHP_VERSION/./}"
NODE_MAJOR=24
case "$(dpkg --print-architecture)" in amd64|arm64) ;; *) die "FrankenPHP packages exist only for amd64 and arm64 servers." ;; esac

apt-get update -y
apt_install --no-install-recommends ca-certificates curl gnupg git rsync unzip

CURRENT="$(dpkg-query -W -f='${Status}|${Version}\n' php-zts-cli 2>/dev/null | awk -F'|' '$1=="install ok installed"{print $2}' | cut -d. -f1,2 || true)"

log "Repository of the official FrankenPHP packages (PHP ${PHP_VERSION})"
# Same package names in every series: one PHP version per server.
SOURCE=/etc/apt/sources.list.d/deploydotnet-php.sources
fetch_key "https://pkg.henderkes.com/api/packages/${SERIES}/debian/repository.key" "/etc/apt/keyrings/deploydotnet-php${SERIES}.gpg"
new_source "$SOURCE" <<SRC
# Managed by DeployDotNet
Types: deb
URIs: https://pkg.henderkes.com/api/packages/${SERIES}/debian
Suites: php-zts
Components: main
Signed-By: /etc/apt/keyrings/deploydotnet-php${SERIES}.gpg
SRC
log "Repository of Node.js ${NODE_MAJOR}"
fetch_key https://deb.nodesource.com/gpgkey/nodesource.gpg.key /etc/apt/keyrings/deploydotnet-nodesource.gpg
new_source /etc/apt/sources.list.d/deploydotnet-node.sources <<SRC
# Managed by DeployDotNet
Types: deb
URIs: https://deb.nodesource.com/node_${NODE_MAJOR}.x
Suites: nodistro
Components: main
Signed-By: /etc/apt/keyrings/deploydotnet-nodesource.gpg
SRC
apt-get update -y

# The package comes with a service of its own that takes port 80, which belongs to nginx.
if ! dpkg -s frankenphp >/dev/null 2>&1; then
  systemctl mask frankenphp.service || warn "Could not mask frankenphp.service"
fi

# What Laravel and its first-party packages need, plus the most used extensions. Already inside
# php-zts-cli: ctype, dom, exif, mbstring, opcache, openssl, pcntl, posix, session, sockets, sodium, xml...
# uv lets Reverb go beyond about 1000 connections.
PACKAGES=(frankenphp php-zts-cli)
for ext in apcu bcmath curl fileinfo ftp gd gmp igbinary imagick intl mysqli pdo-mysql pdo-pgsql pdo-sqlite pdo-sqlsrv \
           pgsql redis soap sqlite3 sqlsrv uv xsl zip; do
  PACKAGES+=("php-zts-${ext}")
done
# Extensions the administrator added must follow a change of version too.
if [ -n "$CURRENT" ]; then
  while read -r pkg; do
    case "$pkg" in *-debuginfo|php-zts-lib-*|php-zts-devel) continue ;; esac
    if apt-cache show "$pkg" >/dev/null 2>&1; then PACKAGES+=("$pkg"); fi
  done < <(dpkg-query -W -f='${Package} ${Status}\n' 'php-zts-*' 2>/dev/null | awk '$NF=="installed"{print $1}')
fi

OPTIONS=()
if [ -n "$CURRENT" ] && [ "$CURRENT" != "$PHP_VERSION" ]; then
  log "Switching from PHP ${CURRENT} to PHP ${PHP_VERSION}"
  OPTIONS=(--allow-downgrades)
  # Pin to the new series: with a downgrade apt would otherwise keep the newer packages it has.
  VERSIONED=()
  for pkg in "${PACKAGES[@]}"; do
    version="$(apt-cache madison "$pkg" | awk -v uri="/${SERIES}/" 'index($0, uri) {print $3; exit}')"
    [ -n "$version" ] || die "$pkg is not available for PHP ${PHP_VERSION}"
    VERSIONED+=("${pkg}=${version}")
  done
  PACKAGES=("${VERSIONED[@]}")
fi

log "Installing PHP ${PHP_VERSION}, FrankenPHP and the extensions"
apt_install "${OPTIONS[@]}" "${PACKAGES[@]}"
log "Installing Node.js"
apt_install nodejs

cat > /etc/php-zts/conf.d/99-deploydotnet.ini <<'INI'
; Managed by DeployDotNet: overwritten by every provisioning. Put your own settings in 99-local.ini
expose_php = Off
memory_limit = 256M
; Keep in step with client_max_body_size in the nginx configuration of the sites
upload_max_filesize = 30M
post_max_size = 30M
; Laravel applications have many files
opcache.memory_consumption = 192
opcache.max_accelerated_files = 20000
INI

log "Installing Composer"
COMPOSER_TMP="$(mktemp)"
curl -fsSL https://getcomposer.org/download/latest-stable/composer.phar -o "$COMPOSER_TMP"
EXPECTED="$(curl -fsSL https://getcomposer.org/download/latest-stable/composer.phar.sha256 | awk '{print $1}')"
[ "$(sha256sum "$COMPOSER_TMP" | awk '{print $1}')" = "$EXPECTED" ] || { rm -f "$COMPOSER_TMP"; die "The checksum of composer.phar does not match"; }
install -m 0755 "$COMPOSER_TMP" /usr/local/bin/composer
rm -f "$COMPOSER_TMP"

log "Checking the installation"
[ "$(/usr/bin/php-zts -r 'echo PHP_MAJOR_VERSION.".".PHP_MINOR_VERSION;')" = "$PHP_VERSION" ] || die "The installed PHP is not ${PHP_VERSION}"
/usr/bin/php-zts -v
/usr/bin/frankenphp version
/usr/bin/php-zts /usr/local/bin/composer --version --no-ansi --no-interaction 2>/dev/null
node --version

# Running sites keep the old PHP in memory until they restart.
mapfile -t files < <(grep -lE '^ExecStart=/usr/bin/(php-zts|frankenphp) ' /etc/systemd/system/dd-*.service 2>/dev/null || true)
for file in "${files[@]}"; do
  unit="$(basename "$file")"
  log "Restarting ${unit}"
  # name@.service is a template: restart its running instances.
  systemctl try-restart "${unit/@.service/@*.service}" || warn "${unit} did not restart"
done

log "Laravel runtime ready"
