# Extracts an uploaded folder into the site's persistent files.
# Variables: SITE_USER SHARED_PATH, ARCHIVE (.tar.gz, deleted at the end), DESTINATION (relative to SHARED_PATH),
#            PERSISTENT_FOLDER (the one DESTINATION is in, or empty), OVERWRITE (1/0)

trap 'rm -f "$ARCHIVE"' EXIT

[ -d "$SHARED_PATH" ] || die "Missing folder: $SHARED_PATH"
# The first deploy fills a persistent folder with what the build produced, only if it is not there yet.
if [ -n "$PERSISTENT_FOLDER" ] && [ ! -d "$SHARED_PATH/$PERSISTENT_FOLDER" ]; then
  die "$PERSISTENT_FOLDER is not in place yet: deploy the site first."
fi

# As the app user, not root: the app can write here, so a link it left must not lead anywhere it cannot go.
as_site_user() { sudo -u "$SITE_USER" -- "$@"; }
umask 0027
cd /

TARGET="$SHARED_PATH/$DESTINATION"
log "Extracting into ${TARGET}"
as_site_user mkdir -p "$TARGET"
# Existing folders keep their permissions, and stay links if they are.
if [ "$OVERWRITE" = "1" ]; then EXISTING=--no-overwrite-dir; else EXISTING=--skip-old-files; fi
as_site_user tar -xzf - -C "$TARGET" --no-same-owner --no-same-permissions --keep-directory-symlink "$EXISTING" < "$ARCHIVE" ||
  die "Some files were not extracted (see above). 'Invalid cross-device link' means that a subfolder is a link on the server: upload it separately, with the link as the destination."
