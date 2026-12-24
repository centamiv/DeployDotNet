# Variables: SITE_NAME SITE_USER (empty when it belongs to another site) SITE_ROOT SITE_HOME SERVICE UNIT_FILE NGINX_CONF NGINX_ENABLED ENV_FILE
#            CONFIG_FILES (space separated) MANIFEST DELETE_CERT
#            REDIS_PREFIXES REDIS_KEEP_PREFIXES (space separated: keys to delete, and those of other sites)

log "Stopping service ${SERVICE}"
# The other processes of the site are <service>.<process>.service, or instances <service>.<process>@<n>.service
for unit in $(systemctl list-units --all --plain --no-legend --full "${SERVICE}.*" | awk '{print $1}'); do
  systemctl disable --now "$unit" 2>/dev/null || true
done
systemctl disable --now "$SERVICE" 2>/dev/null || true
rm -f "$UNIT_FILE" /etc/systemd/system/"${SERVICE}".*.service /etc/systemd/system/multi-user.target.wants/"${SERVICE}".*
systemctl daemon-reload

log "Removing the nginx configuration"
rm -f "$NGINX_ENABLED" "$NGINX_CONF"
nginx -t && systemctl reload nginx

if [ "$DELETE_CERT" = "1" ] && [ -d "/etc/letsencrypt/live/${SITE_NAME}" ]; then
  log "Removing the Let's Encrypt certificate"
  certbot delete --non-interactive --cert-name "$SITE_NAME" || warn "certbot delete failed"
fi

# Sessions, cache and queued jobs: a new site with the same name would inherit them.
delete_redis_keys() {
  local password db prefix cursor script
  password="$(sed -n 's/^REDIS_PASSWORD=//p' /etc/deploydotnet/secrets/redis.env)" || return 1
  [ "$(REDISCLI_AUTH="$password" redis-cli -h 127.0.0.1 ping)" = PONG ] || return 1
  # One step of SCAN per call, so Redis keeps serving the other sites. Prints the next cursor.
  script='local r = redis.call("SCAN", ARGV[1], "MATCH", ARGV[2] .. "*", "COUNT", 1000)
    for _, key in ipairs(r[2]) do
      local mine = true
      for i = 3, #ARGV do if key:sub(1, #ARGV[i]) == ARGV[i] then mine = false end end
      if mine then redis.call("UNLINK", key) end
    end
    return r[1]'
  for db in $(REDISCLI_AUTH="$password" redis-cli -h 127.0.0.1 info keyspace | sed -n 's/^db\([0-9]*\):.*/\1/p'); do
    for prefix in $REDIS_PREFIXES; do
      cursor=0
      while :; do
        # shellcheck disable=SC2086
        cursor="$(REDISCLI_AUTH="$password" redis-cli -h 127.0.0.1 -n "$db" eval "$script" 0 "$cursor" "$prefix" $REDIS_KEEP_PREFIXES)" || return 1
        case "$cursor" in 0) break ;; ''|*[!0-9]*) echo "$cursor"; return 1 ;; esac
      done
    done
  done
}
if [ -n "$REDIS_PREFIXES" ] && command -v redis-cli >/dev/null; then
  log "Removing the keys of the site from Redis"
  delete_redis_keys || warn "The keys of the site were not removed from Redis: ${REDIS_PREFIXES}"
fi

log "Removing files"
case "$SITE_ROOT" in /var/www/?*) rm -rf -- "$SITE_ROOT" ;; *) die "Unexpected path: $SITE_ROOT" ;; esac
case "$SITE_HOME" in /var/lib/deploydotnet/?*) rm -rf -- "$SITE_HOME" ;; *) die "Unexpected path: $SITE_HOME" ;; esac
# shellcheck disable=SC2086
rm -f "$ENV_FILE" "$MANIFEST" $CONFIG_FILES
LOGIN_HOME="$(getent passwd "$LOGIN_USER" | cut -d: -f6)"
rm -f "$LOGIN_HOME/.ssh/deploydotnet/${SITE_NAME}_ed25519"{,.pub,.new,.new.pub}

if [ -n "$SITE_USER" ] && id "$SITE_USER" >/dev/null 2>&1; then
  userdel "$SITE_USER" || warn "userdel failed"
fi
log "Site ${SITE_NAME} removed"
