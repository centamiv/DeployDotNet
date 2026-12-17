# Variables: SITE_NAME SITE_USER SITE_ROOT SITE_HOME SERVICE UNIT_FILE NGINX_CONF NGINX_ENABLED ENV_FILE MANIFEST DELETE_CERT

log "Stopping service ${SERVICE}"
systemctl disable --now "$SERVICE" 2>/dev/null || true
rm -f "$UNIT_FILE"
systemctl daemon-reload

log "Removing the nginx configuration"
rm -f "$NGINX_ENABLED" "$NGINX_CONF"
nginx -t && systemctl reload nginx

if [ "$DELETE_CERT" = "1" ] && [ -d "/etc/letsencrypt/live/${SITE_NAME}" ]; then
  log "Removing the Let's Encrypt certificate"
  certbot delete --non-interactive --cert-name "$SITE_NAME" || warn "certbot delete failed"
fi

log "Removing files"
case "$SITE_ROOT" in /var/www/?*) rm -rf -- "$SITE_ROOT" ;; *) die "Unexpected path: $SITE_ROOT" ;; esac
case "$SITE_HOME" in /var/lib/deploydotnet/?*) rm -rf -- "$SITE_HOME" ;; *) die "Unexpected path: $SITE_HOME" ;; esac
rm -f "$ENV_FILE" "$MANIFEST"
LOGIN_HOME="$(getent passwd "$LOGIN_USER" | cut -d: -f6)"
rm -f "$LOGIN_HOME/.ssh/deploydotnet/${SITE_NAME}_ed25519"{,.pub,.new,.new.pub}

if id "$SITE_USER" >/dev/null 2>&1; then
  userdel "$SITE_USER" || warn "userdel failed"
fi
log "Sito ${SITE_NAME} rimosso"
