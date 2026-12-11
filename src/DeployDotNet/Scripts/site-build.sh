# Variables: SITE_ROOT SITE_USER BRANCH PROJECT_PATH DOTNET_CHANNEL
# Prints DD_RELEASE=<id> and DD_ENTRY=<dll> on success.

SRC="$SITE_ROOT/src"
cd "$SRC"

log "Aggiornamento sorgenti (${BRANCH})"
as_login_user git fetch --prune origin "+refs/heads/${BRANCH}:refs/remotes/origin/${BRANCH}"
as_login_user git checkout -B "$BRANCH" "origin/$BRANCH"
as_login_user git reset --hard "origin/$BRANCH"
as_login_user git clean -ffdx
COMMIT="$(as_login_user git rev-parse --short HEAD)"
RELEASE="$(date -u +%Y%m%d%H%M%S)-${COMMIT}"

if [ ! -f "$PROJECT_PATH" ]; then
  echo "Progetti presenti nel repository:"
  as_login_user git ls-files '*.csproj' | sed 's/^/  /'
  die "Progetto non trovato: $PROJECT_PATH (correggilo da Aggiorna sito > Impostazioni)"
fi

# Pin the SDK channel unless the repository has its own global.json.
if [ ! -f "$SRC/global.json" ]; then
  SDK_VERSION="$(dotnet --list-sdks | awk '{print $1}' | grep "^${DOTNET_CHANNEL}\." | sort -V | tail -1 || true)"
  [ -n "$SDK_VERSION" ] || die "Nessun SDK ${DOTNET_CHANNEL} installato: esegui il provisioning del server"
  as_login_user dotnet new globaljson --sdk-version "$SDK_VERSION" --roll-forward latestFeature --force >/dev/null
fi

BUILD_DIR="$SITE_ROOT/.build-$RELEASE"
rm -rf "$BUILD_DIR"
install -d -m 0755 -o "$LOGIN_USER" -g "$LOGIN_USER" "$BUILD_DIR"

log "dotnet publish ${PROJECT_PATH} (Release)"
as_login_user dotnet publish "$PROJECT_PATH" -c Release -o "$BUILD_DIR" --nologo

# Entry assembly: the dll with a runtimeconfig.json; prefer the one named like the project.
PROJECT_BASENAME="$(basename "$PROJECT_PATH" .csproj)"
if [ -f "$BUILD_DIR/${PROJECT_BASENAME}.runtimeconfig.json" ]; then
  ENTRY="${PROJECT_BASENAME}.dll"
else
  mapfile -t RC < <(cd "$BUILD_DIR" && ls -1 *.runtimeconfig.json 2>/dev/null)
  [ "${#RC[@]}" -eq 1 ] || die "Impossibile determinare l'assembly di avvio (${#RC[@]} runtimeconfig trovati)"
  ENTRY="${RC[0]%.runtimeconfig.json}.dll"
fi

log "Stage della release ${RELEASE}"
TARGET="$SITE_ROOT/releases/$RELEASE"
mv "$BUILD_DIR" "$TARGET"
# App files: owned by root, readable (not writable) by the app user.
chown -R root:"$SITE_USER" "$TARGET"
find "$TARGET" -type d -exec chmod 0750 {} +
find "$TARGET" -type f -exec chmod 0640 {} +

echo "DD_RELEASE=${RELEASE}"
echo "DD_ENTRY=${ENTRY}"
