# Variables: SITE_ROOT SERVICE RELEASE PORT HEALTH_PATH KEEP_RELEASES DISCARD_ON_FAILURE (1 = fresh build: delete it if it fails)

TARGET="releases/$RELEASE"
[ -d "$SITE_ROOT/$TARGET" ] || die "Release non trovata: $RELEASE"
PREVIOUS="$(readlink "$SITE_ROOT/current" 2>/dev/null || true)"

switch_to() {
  ln -sfn "$1" "$SITE_ROOT/current.new"
  mv -Tf "$SITE_ROOT/current.new" "$SITE_ROOT/current"   # atomic swap
}

healthy() {
  for _ in $(seq 1 30); do
    code="$(curl -s -o /dev/null -w '%{http_code}' "http://127.0.0.1:${PORT}${HEALTH_PATH}" || true)"
    # Any HTTP answer below 500 means Kestrel is up and the app started.
    if [ "$code" -ge 200 ] 2>/dev/null && [ "$code" -lt 500 ]; then
      echo "Health check OK (HTTP $code)"; return 0
    fi
    sleep 1
  done
  return 1
}

log "Attivazione ${RELEASE}"
switch_to "$TARGET"
systemctl restart "$SERVICE"

if ! healthy; then
  warn "Health check fallito, ultime righe di log:"
  journalctl -u "$SERVICE" -n 60 --no-pager || true
  if [ -n "$PREVIOUS" ] && [ "$PREVIOUS" != "$TARGET" ]; then
    log "Rollback a ${PREVIOUS}"
    switch_to "$PREVIOUS"
    systemctl restart "$SERVICE"
  fi
  if [ "${DISCARD_ON_FAILURE:-0}" = "1" ] && [ "$(readlink "$SITE_ROOT/current")" != "$TARGET" ]; then
    rm -rf -- "${SITE_ROOT:?}/$TARGET"
    echo "Release ${RELEASE} scartata"
  fi
  die "Deploy di ${RELEASE} non riuscito"
fi

log "Pulizia vecchie release (tengo ${KEEP_RELEASES})"
cd "$SITE_ROOT/releases"
CURRENT_NAME="$(basename "$(readlink "$SITE_ROOT/current")")"
ls -1 | sort -r | tail -n +"$((KEEP_RELEASES + 1))" | while read -r old; do
  [ "$old" = "$CURRENT_NAME" ] || rm -rf -- "$old"
done
