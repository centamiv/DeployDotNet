# Aligns the site's systemd units with the files just written: what is no longer there is stopped and
# removed, the rest is enabled. Variables: SERVICE, UNIT_FILES (file names), ENABLE_UNITS (unit names)

cd /etc/systemd/system
in_list() { case " $2 " in *" $1 "*) return 0 ;; *) return 1 ;; esac; }

systemctl daemon-reload
# Units of this site that systemd knows (loaded) or starts at boot (enabled). Site names have no dots.
known="$(
  systemctl list-units --all --plain --no-legend --full "${SERVICE}.*" | awk '{print $1}'
  for link in multi-user.target.wants/"${SERVICE}".*; do if [ -L "$link" ]; then basename "$link"; fi; done
)"
for unit in $(printf '%s\n' "$known" | sort -u); do
  case "$unit" in *.service) ;; *) continue ;; esac
  in_list "$unit" "$ENABLE_UNITS" && continue
  log "Removing ${unit}"
  systemctl disable --now "$unit" || warn "Could not stop ${unit}"
done
for file in "${SERVICE}".*.service; do
  if [ -f "$file" ] && ! in_list "$file" "$UNIT_FILES"; then rm -f "$file"; fi
done

systemctl daemon-reload
# shellcheck disable=SC2086
systemctl enable $ENABLE_UNITS
