# Runs one artisan command in the active release. Variables: SITE_ROOT ARGUMENTS (one per line), plus
# those of laravel-runtime.sh

[ -d "$SITE_ROOT/current/" ] || die "The site has no active release yet: deploy it first."
mapfile -t args < <(printf '%s' "$ARGUMENTS")
[ "${#args[@]}" -gt 0 ] || die "No command given."
run_artisan "$(readlink -f "$SITE_ROOT/current")" "${args[@]}"
