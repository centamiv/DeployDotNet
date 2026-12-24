# Variables: ACCESS_FILE ACCESS_USER ACCESS_PASSWORD
# Password file of a protected site: only the hash is stored, readable by nginx and root.

command -v openssl >/dev/null || die "openssl is not installed: run Provision server."
umask 077
hash="$(printf '%s\n' "$ACCESS_PASSWORD" | openssl passwd -6 -stdin)"
case "$hash" in '$6$'*) ;; *) die "Could not hash the password" ;; esac

install -d -m 0755 "$(dirname "$ACCESS_FILE")"
tmp="$(mktemp "${ACCESS_FILE}.XXXXXX")"
printf '%s:%s\n' "$ACCESS_USER" "$hash" > "$tmp"
chown root:www-data "$tmp"; chmod 0640 "$tmp"
mv -f "$tmp" "$ACCESS_FILE"
log "Access credentials saved for user ${ACCESS_USER}"
