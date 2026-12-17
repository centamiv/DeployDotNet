# Variables: SITE_ROOT SITE_USER BRANCH PROJECT_PATH DOTNET_CHANNEL PERSISTENT_FOLDERS
# Prints DD_RELEASE=<id> and DD_ENTRY=<dll> on success.

SRC="$SITE_ROOT/src"
cd "$SRC"

log "Updating sources (${BRANCH})"
as_login_user git fetch --prune origin "+refs/heads/${BRANCH}:refs/remotes/origin/${BRANCH}"
as_login_user git checkout -B "$BRANCH" "origin/$BRANCH"
as_login_user git reset --hard "origin/$BRANCH"
as_login_user git clean -ffdx
COMMIT="$(as_login_user git rev-parse --short HEAD)"
RELEASE="$(date -u +%Y%m%d%H%M%S)-${COMMIT}"

if [ ! -f "$PROJECT_PATH" ]; then
  echo "Projects in the repository:"
  as_login_user git ls-files '*.csproj' | sed 's/^/  /'
  die "Project not found: $PROJECT_PATH (fix it from Manage site > Settings)"
fi

# SDKs that a repository's global.json asks for and apt does not provide (apt ships only the
# 1xx feature band) go here, side by side, and are used for builds only: the app still runs
# on the runtime installed by apt.
EXTRA_DOTNET=/opt/deploydotnet/dotnet
DOTNET_ENV=()

# Runs dotnet as the login user, with the extra SDK install when this build needs it.
run_dotnet() { as_login_user env "${DOTNET_ENV[@]}" dotnet "$@"; }

# True when the SDK resolution for this folder (global.json included) succeeds.
sdk_resolves() { run_dotnet --version >/dev/null 2>&1; }

use_extra_sdks() {
  DOTNET_ENV=(DOTNET_ROOT="$EXTRA_DOTNET" DOTNET_MULTILEVEL_LOOKUP=0 PATH="$EXTRA_DOTNET:/usr/local/bin:/usr/bin:/bin")
}

if [ ! -f "$SRC/global.json" ]; then
  # Pin the SDK channel unless the repository has its own global.json.
  SDK_VERSION="$(dotnet --list-sdks | awk '{print $1}' | grep "^${DOTNET_CHANNEL}\." | sort -V | tail -1 || true)"
  [ -n "$SDK_VERSION" ] || die "No ${DOTNET_CHANNEL} SDK installed: run the server provisioning"
  as_login_user dotnet new globaljson --sdk-version "$SDK_VERSION" --roll-forward latestFeature --force >/dev/null
elif ! sdk_resolves; then
  WANTED="$(python3 -c 'import json,sys; print(json.load(open(sys.argv[1])).get("sdk", {}).get("version", ""))' "$SRC/global.json" 2>/dev/null || true)"
  [[ "$WANTED" =~ ^[0-9]+\.[0-9]+\.[0-9]{3,}(-[A-Za-z0-9.]+)?$ ]] \
    || die "global.json asks for an SDK that is not installed, and its version (\"${WANTED}\") cannot be installed automatically."
  use_extra_sdks
  if ! sdk_resolves; then
    log "Installing .NET SDK ${WANTED} (required by global.json) in ${EXTRA_DOTNET}"
    INSTALLER="$(mktemp)"
    curl -fsSL https://dot.net/v1/dotnet-install.sh -o "$INSTALLER" || die "Cannot download dotnet-install.sh from dot.net"
    install -d -m 0755 "$EXTRA_DOTNET"
    if ! bash "$INSTALLER" --version "$WANTED" --install-dir "$EXTRA_DOTNET" --no-path; then
      # That exact version may not exist (e.g. 10.0.400 with rollForward): take the newest of its feature band.
      MAJOR_MINOR="${WANTED%.*}"; PATCH="${WANTED##*.}"; PATCH="${PATCH%%-*}"
      BAND="${MAJOR_MINOR}.${PATCH:0:1}xx"
      warn "SDK ${WANTED} is not available: installing the latest ${BAND} SDK instead"
      bash "$INSTALLER" --channel "$BAND" --install-dir "$EXTRA_DOTNET" --no-path || { rm -f "$INSTALLER"; die "Installing the .NET SDK failed"; }
    fi
    rm -f "$INSTALLER"
    chmod -R a+rX "$EXTRA_DOTNET"
    sdk_resolves || die "The installed SDK still does not match global.json. SDKs available: $(run_dotnet --list-sdks | awk '{print $1}' | tr '\n' ' ')"
  fi
  log "Using .NET SDK $(run_dotnet --version) from ${EXTRA_DOTNET} (global.json)"
fi

BUILD_DIR="$SITE_ROOT/.build-$RELEASE"
rm -rf "$BUILD_DIR"
install -d -m 0755 -o "$LOGIN_USER" -g "$LOGIN_USER" "$BUILD_DIR"

log "dotnet publish ${PROJECT_PATH} (Release)"
run_dotnet publish "$PROJECT_PATH" -c Release -o "$BUILD_DIR" --nologo

# Entry assembly: the dll with a runtimeconfig.json; prefer the one named like the project.
PROJECT_BASENAME="$(basename "$PROJECT_PATH" .csproj)"
if [ -f "$BUILD_DIR/${PROJECT_BASENAME}.runtimeconfig.json" ]; then
  ENTRY="${PROJECT_BASENAME}.dll"
else
  mapfile -t RC < <(cd "$BUILD_DIR" && ls -1 *.runtimeconfig.json 2>/dev/null)
  [ "${#RC[@]}" -eq 1 ] || die "Cannot determine the entry assembly (${#RC[@]} runtimeconfig files found)"
  ENTRY="${RC[0]%.runtimeconfig.json}.dll"
fi

log "Staging release ${RELEASE}"
TARGET="$SITE_ROOT/releases/$RELEASE"
mv "$BUILD_DIR" "$TARGET"

# Persistent folders: the release is read-only, so each one becomes a link to the same folder in
# shared/, which the service may write and which survives deploys. The first time, whatever the
# publish produced there (seed files) is copied into shared/; after that shared/ wins.
SHARED="$SITE_ROOT/shared"
for folder in ${PERSISTENT_FOLDERS:-}; do
  case "/$folder/" in */../*|*/./*|//*) die "Invalid persistent folder: $folder" ;; esac
  dest="$SHARED/$folder"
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
      chown "$SITE_USER":"$SITE_USER" "$SHARED/$rel"; chmod 0750 "$SHARED/$rel"
      rel="$(dirname "$rel")"
    done
    chown -R "$SITE_USER":"$SITE_USER" "$dest"
  fi
  rm -rf "$link"
  mkdir -p "$(dirname "$link")"
  ln -s "$dest" "$link"
done
# App files: owned by root, readable (not writable) by the app user.
chown -R root:"$SITE_USER" "$TARGET"
find "$TARGET" -type d -exec chmod 0750 {} +
find "$TARGET" -type f -exec chmod 0640 {} +

echo "DD_RELEASE=${RELEASE}"
echo "DD_ENTRY=${ENTRY}"
