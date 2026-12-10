# ---- common helpers (prepended to every script) ----
log()  { printf '\n==> %s\n' "$*"; }
warn() { printf 'WARN: %s\n' "$*" >&2; }
die()  { printf 'ERROR: %s\n' "$*" >&2; exit 1; }

[ "$(id -u)" -eq 0 ] || die "Questo script deve girare come root (sudo)."
LOGIN_USER="${SUDO_USER:-root}"

# Runs a command as the SSH login user (the one allowed to pull from GitHub).
as_login_user() { sudo -u "$LOGIN_USER" -H "$@"; }
