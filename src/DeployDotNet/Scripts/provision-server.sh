# Base setup, common to every stack. Runtimes: provision-*.sh. Databases and Redis: service-install.sh

log "Updating package indexes"
apt-get update -y

log "Base packages (nginx, git, ufw, certbot, unattended-upgrades)"
apt_install --no-install-recommends \
  ca-certificates curl git rsync nginx ufw certbot python3-certbot-nginx \
  unattended-upgrades software-properties-common acl unzip python3

# Security updates installed automatically (also covers .NET, which comes from Ubuntu's feeds).
dpkg-reconfigure -f noninteractive unattended-upgrades || true

log "Firewall (ufw): SSH + HTTP/HTTPS"
ufw allow OpenSSH
ufw allow 'Nginx Full'
ufw --force enable

log "Configuring nginx"
rm -f /etc/nginx/sites-enabled/default
cat > /etc/nginx/conf.d/deploydotnet.conf <<'NGINX'
# Managed by DeployDotNet
# WebSocket upgrade map (needed by Blazor Server, SignalR, Reverb)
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

log "DeployDotNet directories"
install -d -m 0755 /etc/deploydotnet /etc/deploydotnet/sites /etc/deploydotnet/frankenphp
install -d -m 0700 /etc/deploydotnet/env
install -d -m 0755 /var/lib/deploydotnet /var/www

log "GitHub host key for ${LOGIN_USER}"
LOGIN_HOME="$(getent passwd "$LOGIN_USER" | cut -d: -f6)"
as_login_user mkdir -p "$LOGIN_HOME/.ssh"
as_login_user chmod 700 "$LOGIN_HOME/.ssh"
if ! as_login_user ssh-keygen -F github.com >/dev/null 2>&1; then
  ssh-keyscan -t ed25519,ecdsa,rsa github.com 2>/dev/null | as_login_user tee -a "$LOGIN_HOME/.ssh/known_hosts" >/dev/null
fi

log "Base setup completed"
