# ---- apt repository helpers ----
install -d -m 0755 /etc/apt/keyrings

# Downloads a signing key (armored or binary) into a dearmored keyring.
fetch_key() { # url dest
  local tmp; tmp="$(mktemp)"
  curl -fsSL "$1" -o "$tmp"
  if grep -q 'BEGIN PGP' "$tmp"; then gpg --dearmor --yes -o "$2" "$tmp"; else install -m 0644 "$tmp" "$2"; fi
  chmod 0644 "$2"; rm -f "$tmp"
}

# If the run fails, repositories it added are removed and those it changed are put back, so a bad
# source never leaves apt broken (unattended-upgrades included).
ADDED_SOURCES=()
SOURCES_BACKUP="$(mktemp -d)"
new_source() { # file: content on stdin
  if [ -f "$1" ]; then cp -a "$1" "$SOURCES_BACKUP/"; fi
  cat > "$1"; ADDED_SOURCES+=("$1")
}
cleanup_on_failure() {
  local rc=$? file
  if [ "$rc" -ne 0 ] && [ "${#ADDED_SOURCES[@]}" -gt 0 ]; then
    warn "Installation failed: undoing the changes to the repositories (${ADDED_SOURCES[*]})"
    for file in "${ADDED_SOURCES[@]}"; do
      rm -f "$file"
      if [ -f "$SOURCES_BACKUP/${file##*/}" ]; then cp -a "$SOURCES_BACKUP/${file##*/}" "$file"; fi
    done
    apt-get update -y >/dev/null 2>&1 || true
  fi
  rm -rf "$SOURCES_BACKUP"
  exit "$rc"
}
trap cleanup_on_failure EXIT
