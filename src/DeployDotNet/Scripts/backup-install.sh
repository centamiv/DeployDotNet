# Variables: ON_CALENDAR (systemd calendar expression)
# The runner and its configuration are already in place.

log "Installing the backup tools"
missing=()
for package in restic jq rsync curl openssh-client; do
  dpkg -s "$package" >/dev/null 2>&1 || missing+=("$package")
done
if [ "${#missing[@]}" -gt 0 ]; then
  apt-get update -q
  apt_install "${missing[@]}"
fi

cat >/etc/systemd/system/dd-backup.service <<UNIT
[Unit]
Description=DeployDotNet backup
Wants=network-online.target
After=network-online.target

[Service]
Type=oneshot
ExecStart=/usr/bin/bash /usr/local/lib/deploydotnet/backup.sh run
Nice=10
IOSchedulingClass=idle
UNIT

cat >/etc/systemd/system/dd-backup.timer <<UNIT
[Unit]
Description=DeployDotNet daily backup

[Timer]
OnCalendar=${ON_CALENDAR}
RandomizedDelaySec=10m
Persistent=true

[Install]
WantedBy=timers.target
UNIT
systemctl daemon-reload

# For an SFTP destination: its own key, to authorize on the storage account.
key=/etc/deploydotnet/secrets/backup_ed25519
install -d -m 0700 /etc/deploydotnet/secrets
[ -f "$key" ] || ssh-keygen -q -t ed25519 -N '' -C "deploydotnet-backup@$(hostname)" -f "$key"
