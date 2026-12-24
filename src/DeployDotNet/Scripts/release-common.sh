# ---- release helpers (prepended to the site-build-*.sh scripts) ----
# Variables: SITE_ROOT SITE_USER BRANCH PERSISTENT_FOLDERS

SRC="$SITE_ROOT/src"

# Brings the sources to the head of the branch and picks the release id.
# Sets RELEASE, TARGET and BUILD_DIR (created empty, owned by the login user).
update_sources() {
  cd "$SRC"
  log "Updating sources (${BRANCH})"
  as_login_user git fetch --prune origin "+refs/heads/${BRANCH}:refs/remotes/origin/${BRANCH}"
  as_login_user git checkout -B "$BRANCH" "origin/$BRANCH"
  as_login_user git reset --hard "origin/$BRANCH"
  as_login_user git clean -ffdx
  local commit; commit="$(as_login_user git rev-parse --short HEAD)"
  RELEASE="$(date -u +%Y%m%d%H%M%S)-${commit}"
  TARGET="$SITE_ROOT/releases/$RELEASE"
  BUILD_DIR="$SITE_ROOT/.build-$RELEASE"
}

create_build_dir() {
  rm -rf "$BUILD_DIR"
  install -d -m 0755 -o "$LOGIN_USER" -g "$LOGIN_USER" "$BUILD_DIR"
}

stage_release() {
  log "Staging release ${RELEASE}"
  mv "$BUILD_DIR" "$TARGET"
}

# Persistent folders: the release is read-only, so each one becomes a link to the same folder in
# shared/, which the service may write and which survives deploys. The first time, whatever the
# build produced there (seed files) is copied into shared/; after that shared/ wins.
link_persistent_folders() {
  local shared="$SITE_ROOT/shared" folder dest link rel
  for folder in ${PERSISTENT_FOLDERS:-}; do
    case "/$folder/" in */../*|*/./*|//*) die "Invalid persistent folder: $folder" ;; esac
    dest="$shared/$folder"
    link="$TARGET/$folder"
    if [ ! -d "$dest" ]; then
      mkdir -p "$dest"
      if [ -d "$link" ] && [ ! -L "$link" ]; then
        cp -a "$link/." "$dest/"
        log "Persistent folder ${folder}: created in shared/ with the published content"
      else
        log "Persistent folder ${folder}: created in shared/"
      fi
      # Every level created under shared/ belongs to the app user.
      rel="$folder"
      while [ -n "$rel" ] && [ "$rel" != "." ]; do
        chown "$SITE_USER":"$SITE_USER" "$shared/$rel"; chmod 0750 "$shared/$rel"
        rel="$(dirname "$rel")"
      done
      chown -R "$SITE_USER":"$SITE_USER" "$dest"
    fi
    rm -rf "$link"
    mkdir -p "$(dirname "$link")"
    ln -s "$dest" "$link"
  done
}
