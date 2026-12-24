# ---- Laravel release helpers ----
# Variables: SITE_USER SITE_HOME SHARED_PATH SHARES_WITH_PATH ENV_DEFAULTS ENV_SECRETS MIGRATE (1/0)

# Runs artisan in a release as the app user, with the same variables as the services: systemd itself
# reads the env files. Only artisan optimize needs to write to bootstrap/cache.
run_artisan() { # release-folder arguments...
  local release="$1"; shift
  local args=("${@//\$/\$\$}")   # systemd would expand $NAME in the arguments
  systemd-run --quiet --collect --wait --pipe --service-type=exec \
    -p User="$SITE_USER" -p Group="$SITE_USER" -p UMask=0027 \
    -p WorkingDirectory="$release" -p Environment="HOME=$SITE_HOME" \
    -p EnvironmentFile="$ENV_DEFAULTS" -p EnvironmentFile="$ENV_SECRETS" -p UnsetEnvironment=COMPOSER_AUTH \
    -p NoNewPrivileges=yes -p PrivateTmp=yes -p ProtectHome=yes -p ProtectSystem=strict \
    -p ReadWritePaths="$SITE_HOME $SHARED_PATH ${SHARES_WITH_PATH:-} $release/bootstrap/cache" \
    -- /usr/bin/php-zts artisan "${args[@]}" --no-interaction
}

# Called before a release is started or restarted. The cached configuration holds the values of the
# variables, so it is rebuilt every time: a rollback or a changed variable must not find old values.
prepare_release() { # release-folder
  if [ "${MIGRATE:-0}" = "1" ]; then
    log "Database migrations"
    run_artisan "$1" migrate --force || return 1
  fi
  log "Caching configuration, routes, events and views"
  run_artisan "$1" optimize || return 1
}
