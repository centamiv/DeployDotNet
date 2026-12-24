# Variables: SITE_ROOT SERVICE RELEASE PORT HEALTH_PATH KEEP_RELEASES
#            WORKER_UNITS (processes beside the web one), DISCARD_ON_FAILURE (1 = fresh build: delete it if it fails)
# prepare_release, if the stack defines it, runs before the switch: its failure leaves the site untouched.

TARGET="releases/$RELEASE"
[ -d "$SITE_ROOT/$TARGET" ] || die "Release not found: $RELEASE"
PREVIOUS="$(readlink "$SITE_ROOT/current" 2>/dev/null || true)"

switch_to() {
  ln -sfn "$1" "$SITE_ROOT/current.new"
  mv -Tf "$SITE_ROOT/current.new" "$SITE_ROOT/current"   # atomic swap
}

healthy() {
  for _ in $(seq 1 30); do
    code="$(curl -s -o /dev/null -w '%{http_code}' "http://127.0.0.1:${PORT}${HEALTH_PATH}" || true)"
    # Any HTTP answer below 500 means the web server is up and the app started.
    if [ "$code" -ge 200 ] 2>/dev/null && [ "$code" -lt 500 ]; then
      echo "Health check OK (HTTP $code)"; return 0
    fi
    sleep 1
  done
  return 1
}

discard_release() {
  if [ "${DISCARD_ON_FAILURE:-0}" = "1" ] && [ "$(readlink "$SITE_ROOT/current" 2>/dev/null || true)" != "$TARGET" ]; then
    rm -rf -- "${SITE_ROOT:?}/$TARGET"
    echo "Release ${RELEASE} discarded"
  fi
}

if declare -F prepare_release >/dev/null && ! prepare_release "$SITE_ROOT/$TARGET"; then
  discard_release
  die "Preparing ${RELEASE} failed: it was not activated"
fi

log "Activating ${RELEASE}"
switch_to "$TARGET"
# A unit that signals readiness makes systemctl fail when the app does not start: the health check decides.
systemctl restart "$SERVICE" || true

if ! healthy; then
  warn "Health check failed, last log lines:"
  journalctl -u "$SERVICE" -n 60 --no-pager || true
  if [ -n "$PREVIOUS" ] && [ "$PREVIOUS" != "$TARGET" ]; then
    log "Rolling back to ${PREVIOUS}"
    switch_to "$PREVIOUS"
    systemctl restart "$SERVICE" || true
  fi
  discard_release
  die "Deploy of ${RELEASE} failed"
fi

restart_workers

log "Cleaning up old releases (keeping ${KEEP_RELEASES})"
cd "$SITE_ROOT/releases"
CURRENT_NAME="$(basename "$(readlink "$SITE_ROOT/current")")"
ls -1 | sort -r | tail -n +"$((KEEP_RELEASES + 1))" | while read -r old; do
  [ "$old" = "$CURRENT_NAME" ] || rm -rf -- "$old"
done
