# ---- service helpers ----

# Restarts the processes beside the web one, and says which ones do not stay up (not fatal: the web
# part works, and systemd keeps trying).
restart_workers() {
  [ -n "${WORKER_UNITS:-}" ] || return 0
  local unit
  log "Restarting the processes: ${WORKER_UNITS}"
  # shellcheck disable=SC2086
  systemctl restart $WORKER_UNITS || true
  sleep 4
  for unit in $WORKER_UNITS; do
    systemctl is-active --quiet "$unit" && continue
    warn "${unit} is not running, last log lines:"
    journalctl -u "$unit" -n 15 --no-pager || true
  done
}
