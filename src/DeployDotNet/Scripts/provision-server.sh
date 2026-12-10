# Variables: DOTNET_CHANNELS (e.g. "10.0 11.0"), INSTALL_POSTGRES (1/0), INSTALL_MARIADB (1/0)

log "Aggiornamento indici pacchetti"
apt-get update -y

log "Pacchetti di base (nginx, git, ufw, certbot, unattended-upgrades)"
apt-get install -y --no-install-recommends \
  ca-certificates curl git rsync nginx ufw certbot python3-certbot-nginx \
  unattended-upgrades software-properties-common acl

# Security updates installed automatically (also covers .NET when installed from apt).
dpkg-reconfigure -f noninteractive unattended-upgrades || true

log "Installazione .NET SDK: ${DOTNET_CHANNELS}"
# Microsoft-supported route on Ubuntu: Ubuntu archive, then the dotnet/backports PPA.
# All channels come from the same feed and live side by side in /usr/lib/dotnet.
for ch in ${DOTNET_CHANNELS}; do
  pkg="dotnet-sdk-${ch}"
  if dpkg -s "$pkg" >/dev/null 2>&1; then
    echo "$pkg già installato"; continue
  fi
  if ! apt-cache show "$pkg" >/dev/null 2>&1; then
    if ! grep -rqs "dotnet/backports" /etc/apt/sources.list.d/; then
      log "Aggiungo il PPA dotnet/backports"
      add-apt-repository -y ppa:dotnet/backports
      apt-get update -y
    fi
  fi
  apt-cache show "$pkg" >/dev/null 2>&1 || die "$pkg non disponibile per questa versione di Ubuntu"
  apt-get install -y "$pkg"
done
dotnet --list-sdks

if [ "${INSTALL_POSTGRES}" = "1" ]; then
  log "PostgreSQL"
  apt-get install -y postgresql
  systemctl enable --now postgresql
fi

if [ "${INSTALL_MARIADB}" = "1" ]; then
  log "MariaDB"
  apt-get install -y mariadb-server
  systemctl enable --now mariadb
fi

log "Firewall (ufw): SSH + HTTP/HTTPS"
ufw allow OpenSSH
ufw allow 'Nginx Full'
ufw --force enable

log "Configurazione nginx"
rm -f /etc/nginx/sites-enabled/default
cat > /etc/nginx/conf.d/deploydotnet.conf <<'NGINX'
# Managed by DeployDotNet
# WebSocket upgrade map (needed by Blazor Server / SignalR)
map $http_upgrade $connection_upgrade {
    default upgrade;
    ''      close;
}
NGINX
# Hide the nginx version, unless nginx.conf already sets server_tokens (duplicates are fatal).
if ! grep -Eqs '^\s*server_tokens\s' /etc/nginx/nginx.conf; then
  echo 'server_tokens off;' >> /etc/nginx/conf.d/deploydotnet.conf
fi
# Catch-all vhost: requests for hosts we don't serve are dropped instead of
# landing on whichever site happens to be first (Microsoft recommends a default server).
cat > /etc/nginx/sites-available/000-deploydotnet-default.conf <<'NGINX'
# Managed by DeployDotNet
server {
    listen 80 default_server;
    listen [::]:80 default_server;
    listen 443 ssl default_server;
    listen [::]:443 ssl default_server;
    server_name _;
    ssl_reject_handshake on;
    return 444;
}
NGINX
ln -sfn /etc/nginx/sites-available/000-deploydotnet-default.conf /etc/nginx/sites-enabled/000-deploydotnet-default.conf

nginx -t
systemctl enable nginx
systemctl reload nginx || systemctl restart nginx

log "Directory di DeployDotNet"
install -d -m 0755 /etc/deploydotnet /etc/deploydotnet/sites
install -d -m 0700 /etc/deploydotnet/env
install -d -m 0755 /var/lib/deploydotnet /var/www

log "Host key di GitHub per ${LOGIN_USER}"
LOGIN_HOME="$(getent passwd "$LOGIN_USER" | cut -d: -f6)"
as_login_user mkdir -p "$LOGIN_HOME/.ssh"
as_login_user chmod 700 "$LOGIN_HOME/.ssh"
if ! as_login_user ssh-keygen -F github.com >/dev/null 2>&1; then
  ssh-keyscan -t ed25519,ecdsa,rsa github.com 2>/dev/null | as_login_user tee -a "$LOGIN_HOME/.ssh/known_hosts" >/dev/null
fi

log "Provisioning completato"
