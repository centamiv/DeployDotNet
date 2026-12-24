# Variables: PROJECT_PATH (folder with artisan, "." for the root), REQUIRED_PACKAGES, BUILD_SSR (1/0), DEV_PACKAGES (1/0),
#            BUILD_VARIABLES (KEY=value lines for the asset build), COMPOSER_CREDENTIALS (COMPOSER_AUTH json),
#            SHARES_WITH_PATH (shared/ of the site whose files this one uses, or empty),
#            SQLITE_FILE (empty when the site uses another database), plus those of release-common.sh
# Prints DD_RELEASE=<id> and DD_FRAMEWORK=<laravel version> on success.

PHP=/usr/bin/php-zts
COMPOSER=/usr/local/bin/composer
if [ ! -x "$PHP" ] || [ ! -x /usr/bin/frankenphp ] || [ ! -f "$COMPOSER" ]; then
  die "PHP, FrankenPHP or Composer is not installed: run Provision server and choose Laravel."
fi

update_sources

APP="$SRC"
[ "$PROJECT_PATH" = "." ] || APP="$SRC/$PROJECT_PATH"
if [ ! -f "$APP/artisan" ] || [ ! -f "$APP/composer.json" ]; then
  echo "Laravel applications in the repository (folders with an artisan file):"
  as_login_user git ls-files 'artisan' '*/artisan' | sed -E 's#(^|/)artisan$##; s#^$#.#; s/^/  /'
  die "No Laravel application in: $PROJECT_PATH (fix it from Manage site > Settings)"
fi
[ -f "$APP/composer.lock" ] || die "composer.lock is missing: commit it, so the server installs the versions you tested."
cd "$APP"

# Installed version of a package according to composer.lock (nothing if it is not there, or only in require-dev).
locked_version() {
  as_login_user "$PHP" -r '
    $lock = json_decode(file_get_contents("composer.lock"), true);
    foreach ($lock["packages"] ?? [] as $p) if ($p["name"] === $argv[1]) echo ltrim($p["version"], "v");' -- "$1"
}

FRAMEWORK="$(locked_version laravel/framework)"
[ -n "$FRAMEWORK" ] || die "laravel/framework is not in composer.lock: this is not a Laravel application."
case "$FRAMEWORK" in
  13.*) ;;
  *) warn "The application uses Laravel ${FRAMEWORK}: DeployDotNet supports Laravel PHP v13, other versions may not work." ;;
esac

missing=""
for package in ${REQUIRED_PACKAGES:-}; do
  [ -n "$(locked_version "$package")" ] || missing="${missing} ${package}"
done
[ -z "$missing" ] || die "Enabled for this site but not in composer.lock:${missing}. Add it with 'composer require' and push, or turn the feature off in Manage site."
for package in laravel/horizon laravel/reverb laravel/octane laravel/pulse laravel/nightwatch; do
  case " ${REQUIRED_PACKAGES:-} " in
    *" $package "*) ;;
    *) [ -z "$(locked_version "$package")" ] || echo "Note: ${package} is installed but not enabled for this site (Manage site > Processes / Settings)." ;;
  esac
done

log "composer install (Laravel ${FRAMEWORK}, PHP $("$PHP" -r 'echo PHP_VERSION;'))"
# Local packages of the repository ("path" repositories, e.g. ../../packages/x) are copied into vendor/
# instead of linked: the release must not point outside itself.
export COMPOSER_MIRROR_PATH_REPOS=1
run_composer() {
  if [ -n "${COMPOSER_CREDENTIALS:-}" ]; then
    # Through the environment, not the command line, which any local user can read.
    COMPOSER_AUTH="$COMPOSER_CREDENTIALS" sudo --preserve-env=COMPOSER_AUTH,COMPOSER_MIRROR_PATH_REPOS -u "$LOGIN_USER" -H "$PHP" "$COMPOSER" "$@"
  else
    as_login_user env COMPOSER_MIRROR_PATH_REPOS=1 "$PHP" "$COMPOSER" "$@"
  fi
}
NO_DEV=(--no-dev)
if [ "$DEV_PACKAGES" = "1" ]; then NO_DEV=(); fi
run_composer install "${NO_DEV[@]}" --prefer-dist --no-interaction --no-progress --optimize-autoloader

# Value of a key in package.json, e.g. packageManager or scripts.build
package_json() {
  as_login_user "$PHP" -r '
    $value = json_decode(file_get_contents("package.json"), true);
    foreach (array_slice($argv, 1) as $key) $value = $value[$key] ?? null;
    if (is_string($value)) echo $value;' -- "$@"
}

if [ -f package.json ] && [ -n "$(package_json scripts build)" ]; then
  mapfile -t BUILD_ENV < <(printf '%s' "$BUILD_VARIABLES")
  run_js() { as_login_user env "${BUILD_ENV[@]}" "$@"; }
  # pnpm@9.1.0+sha512... in packageManager selects that version; otherwise the latest one.
  spec="$(package_json packageManager)"; spec="${spec%%+*}"
  pick() { case "$spec" in "$1"@*) printf '%s' "$spec" ;; *) printf '%s' "$1" ;; esac; }

  if [ -f pnpm-lock.yaml ]; then RUNNER=(npx --yes "$(pick pnpm)"); INSTALL=(install --frozen-lockfile)
  elif [ -f yarn.lock ]; then RUNNER=(npx --yes "$(pick yarn)"); INSTALL=(install --frozen-lockfile)
  elif [ -f bun.lock ] || [ -f bun.lockb ]; then RUNNER=(npx --yes "$(pick bun)"); INSTALL=(install --frozen-lockfile)
  elif [ -f package-lock.json ]; then RUNNER=(npm); INSTALL=(ci --no-audit --no-fund)
  else RUNNER=(npm); INSTALL=(install --no-audit --no-fund)
  fi

  log "Building the assets (${RUNNER[*]})"
  run_js "${RUNNER[@]}" "${INSTALL[@]}"
  run_js "${RUNNER[@]}" run build
  if [ "$BUILD_SSR" = "1" ] && [ -n "$(package_json scripts build:ssr)" ]; then
    run_js "${RUNNER[@]}" run build:ssr
  fi
elif [ "$BUILD_SSR" = "1" ]; then
  die "Inertia SSR is enabled, but package.json has no build script."
fi

create_build_dir
# A committed .env is ignored: the configuration comes from the site's variables.
EXCLUDES=(--exclude=/.git --exclude=/.env --exclude=/public/hot --exclude=/public/storage)
# The SSR bundle loads its dependencies from node_modules; otherwise only the build needs them.
[ "$BUILD_SSR" = "1" ] || EXCLUDES+=(--exclude=/node_modules)
# Links that leave the application (a path repository forced to symlink) become copies.
as_login_user rsync -a --copy-unsafe-links "${EXCLUDES[@]}" "$APP/" "$BUILD_DIR/"

stage_release
link_persistent_folders

# storage/ is shared by all releases: make sure its structure is complete.
SHARED="$SITE_ROOT/shared"
if [ -n "$SHARES_WITH_PATH" ] && [ ! -L "$SHARED/storage/app" ]; then
  [ -d "$SHARES_WITH_PATH/storage/app" ] || die "Missing folder: $SHARES_WITH_PATH/storage/app"
  # Only what the first release came with may be replaced by the link.
  [ -z "$(find "$SHARED/storage/app" -type f ! -name .gitignore 2>/dev/null | head -1)" ] || die "$SHARED/storage/app already holds files."
  rm -rf "$SHARED/storage/app"
  ln -s "$SHARES_WITH_PATH/storage/app" "$SHARED/storage/app"
  log "storage/app is the one in $SHARES_WITH_PATH"
fi
for folder in app app/public app/private framework framework/cache framework/cache/data framework/sessions \
              framework/views framework/testing logs; do
  install -d -m 0750 -o "$SITE_USER" -g "$SITE_USER" "$SHARED/storage/$folder"
done
ln -s ../storage/app/public "$TARGET/public/storage"   # what artisan storage:link does

if [ -n "$SQLITE_FILE" ]; then
  install -d -m 0750 -o "$SITE_USER" -g "$SITE_USER" "$(dirname "$SQLITE_FILE")"
  [ -f "$SQLITE_FILE" ] || install -m 0640 -o "$SITE_USER" -g "$SITE_USER" /dev/null "$SQLITE_FILE"
fi

# nginx is the only client of FrankenPHP: trust its X-Forwarded-* headers, unless the application has
# its own list (this file, or trustProxies() in bootstrap/app.php, which wins).
if [ ! -f "$TARGET/config/trustedproxy.php" ]; then
  printf "<?php\n\n// Added by DeployDotNet\nreturn ['proxies' => '127.0.0.1'];\n" > "$TARGET/config/trustedproxy.php"
fi

# Octane: its own worker script and Caddyfile, with the listener on loopback only and no admin API
# (Octane binds to every interface, whatever --host says). Prepared whenever the package is there, so
# that every release can run in both modes.
OCTANE="$TARGET/vendor/laravel/octane/src/Commands/stubs"
if [ -f "$OCTANE/Caddyfile" ]; then
  [ -f "$TARGET/public/frankenphp-worker.php" ] || cp "$OCTANE/frankenphp-worker.php" "$TARGET/public/frankenphp-worker.php"
  caddyfile="$TARGET/bootstrap/octane.Caddyfile"
  awk 'NR==1 { print; print "\tdefault_bind 127.0.0.1"; print "\tpersist_config off"; next }
       $1=="admin" { print "\tadmin off"; next }
       { print }' "$OCTANE/Caddyfile" > "$caddyfile"
  if [ "$(head -1 "$OCTANE/Caddyfile" | tr -d '[:space:]')" != "{" ] || [ "$(grep -c '^[[:space:]]*admin off$' "$caddyfile")" != 1 ]; then
    rm -f "$caddyfile"
    case " ${REQUIRED_PACKAGES:-} " in
      *" laravel/octane "*) die "The Caddyfile of this Octane version has an unexpected format: update DeployDotNet." ;;
    esac
  fi
fi

# Owned by root and readable (not writable) by the app user; executables in vendor/ keep their x bit.
# Only bootstrap/cache belongs to the app: artisan optimize writes there while the release is prepared.
chown -R root:"$SITE_USER" "$TARGET"
chmod -R u=rwX,g=rX,o= "$TARGET"
install -d "$TARGET/bootstrap/cache"
rm -f "$TARGET"/bootstrap/cache/config.php "$TARGET"/bootstrap/cache/events.php "$TARGET"/bootstrap/cache/routes-*.php
chown -R "$SITE_USER":"$SITE_USER" "$TARGET/bootstrap/cache"
chmod -R u=rwX,g=rX,o= "$TARGET/bootstrap/cache"

echo "DD_RELEASE=${RELEASE}"
echo "DD_FRAMEWORK=${FRAMEWORK}"
