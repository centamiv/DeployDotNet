# Restarts a site so that it picks up changed variables or units. Variables: SITE_ROOT SERVICE WORKER_UNITS
# If the stack defines prepare_release and it fails, nothing is restarted: the site keeps running as it was.

if [ ! -d "$SITE_ROOT/current/" ]; then
  echo "The site has no active release yet: the change takes effect with the first deploy."
  exit 0
fi
if declare -F prepare_release >/dev/null; then
  prepare_release "$(readlink -f "$SITE_ROOT/current")" || die "Preparing the release failed: the services were not restarted"
fi
log "Restarting ${SERVICE}${WORKER_UNITS:+ and its processes}"
systemctl restart "$SERVICE" || die "${SERVICE} did not start: see Status and logs"
restart_workers
