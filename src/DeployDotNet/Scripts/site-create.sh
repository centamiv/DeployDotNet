# Variables: SITE_NAME SITE_USER SITE_ROOT SITE_HOME REPO_URL BRANCH ENV_FILE

log "Utente di sistema ${SITE_USER}"
if ! id "$SITE_USER" >/dev/null 2>&1; then
  useradd --system --home-dir "$SITE_HOME" --create-home --shell /usr/sbin/nologin "$SITE_USER"
fi
install -d -m 0750 -o "$SITE_USER" -g "$SITE_USER" "$SITE_HOME"

log "Directory del sito in ${SITE_ROOT}"
install -d -m 0755 -o root -g root "$SITE_ROOT" "$SITE_ROOT/releases"
# Writable data for the app (uploads, sqlite, ...). Exposed to the app as DEPLOY_SHARED_PATH.
install -d -m 0750 -o "$SITE_USER" -g "$SITE_USER" "$SITE_ROOT/shared"
# Sources and build output belong to the login user (who can pull from GitHub).
install -d -m 0755 -o "$LOGIN_USER" -g "$LOGIN_USER" "$SITE_ROOT/src"

log "Clone di ${REPO_URL} (${BRANCH})"
if [ ! -d "$SITE_ROOT/src/.git" ]; then
  # With a per-site deploy key, the clone records it in core.sshCommand for later fetches.
  LOGIN_HOME="$(getent passwd "$LOGIN_USER" | cut -d: -f6)"
  KEY="$LOGIN_HOME/.ssh/deploydotnet/${SITE_NAME}_ed25519"
  if [ -f "$KEY" ]; then
    as_login_user git clone -c core.sshCommand="ssh -i $KEY -o IdentitiesOnly=yes" \
      --branch "$BRANCH" --single-branch "$REPO_URL" "$SITE_ROOT/src"
  else
    as_login_user git clone --branch "$BRANCH" --single-branch "$REPO_URL" "$SITE_ROOT/src"
  fi
fi

if [ ! -f "$ENV_FILE" ]; then
  install -D -m 0600 -o root -g root /dev/null "$ENV_FILE"
fi
