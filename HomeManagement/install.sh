#!/usr/bin/env bash
# Installs the hub from ~/Projects/HomeManagement.new as the home-management systemd service, for the user who runs it.
# Run on the hub by deploy.ps1. It is idempotent; the database in ~/.local/share/HomeManagement is kept.
set -euo pipefail

name=HomeManagement
service=home-management
target="$HOME/Projects/$name"
staging="$target.new"

dotnet_path="$HOME/.dotnet/dotnet"
if [ ! -x "$dotnet_path" ]; then
    dotnet_path="$(command -v dotnet)"
fi

# appsettings.json holds the Telegram token and other secrets; only the service user reads it.
chmod 600 "$staging/appsettings.json"

# HTTPS with a private certificate authority, see certificates.sh and ReadMe.md.
# The script runs as root every day, so it must not stay in a folder the service user can write to.
certificates=/etc/home-management
sudo install -m 755 "$staging/certificates.sh" "/usr/local/sbin/$service-certificates"

sudo tee "/etc/systemd/system/$service-certificates.service" > /dev/null <<EOF
[Unit]
Description=Renew the HTTPS certificate of the Home Management hub
After=network-online.target
Wants=network-online.target

[Service]
Type=oneshot
ExecStart=/usr/local/sbin/$service-certificates $(id -gn) $service
EOF

sudo tee "/etc/systemd/system/$service-certificates.timer" > /dev/null <<EOF
[Unit]
Description=Renew the HTTPS certificate of the Home Management hub daily

[Timer]
OnCalendar=*-*-* 04:30:00
Persistent=true

[Install]
WantedBy=timers.target
EOF

# Nightly backup to the USB disk and its restore, see backup.sh, restore.sh and ReadMe.md.
# They run as root as well, so they are copied away like certificates.sh.
if ! python3 -c 'import sqlite3' 2> /dev/null; then
    sudo apt-get install -y python3
fi
backup="/usr/local/lib/$service-backup"
sudo install -d -m 755 "$backup"
sudo install -m 755 "$staging/backup.sh" "$staging/restore.sh" "$backup/"
sudo install -m 644 "$staging/backup-common.sh" "$staging/backup-archive.py" "$backup/"
sudo tee "$backup/settings.sh" > /dev/null <<EOF
: "\${BACKUP_HOME:=$HOME}"
: "\${BACKUP_DISK:=/media/$(id -un)/MyPassport}"
EOF
sudo ln -sfn "$backup/backup.sh" "/usr/local/sbin/$service-backup"
sudo ln -sfn "$backup/restore.sh" "/usr/local/sbin/$service-restore"

sudo tee "/etc/systemd/system/$service-backup.service" > /dev/null <<EOF
[Unit]
Description=Back up the Home Management hub to the USB disk
OnFailure=$service-backup-failed.service

[Service]
Type=oneshot
ExecStart=/usr/local/sbin/$service-backup
SyslogIdentifier=$service-backup
# Everything else on the board goes first.
Nice=19
IOSchedulingClass=idle
# A disk that hangs must end as a failure too.
TimeoutStartSec=2h
EOF

sudo tee "/etc/systemd/system/$service-backup-failed.service" > /dev/null <<EOF
[Unit]
Description=Tell the phone that the backup of the Home Management hub failed

[Service]
Type=oneshot
ExecStart=/usr/local/sbin/$service-backup --notify-failure
EOF

# Before the daily report at 04:00 and the certificates at 04:30.
# Persistent runs a missed backup after the next start; enabling the timer the first time does not start one.
sudo tee "/etc/systemd/system/$service-backup.timer" > /dev/null <<EOF
[Unit]
Description=Back up the Home Management hub every night

[Timer]
OnCalendar=*-*-* 02:30:00
Persistent=true

[Install]
WantedBy=timers.target
EOF

sudo tee "/etc/systemd/system/$service.service" > /dev/null <<EOF
[Unit]
Description=Home Management hub
After=network-online.target
Wants=network-online.target

[Service]
Type=simple
User=$(id -un)
Group=$(id -gn)
# Ports 80 and 443 without running as root.
AmbientCapabilities=CAP_NET_BIND_SERVICE
WorkingDirectory=$target/
Environment=Kestrel__Certificates__Default__Path=$certificates/hub.crt
Environment=Kestrel__Certificates__Default__KeyPath=$certificates/hub.key
Environment=CertificateAuthorityPath=$certificates/ca.crt
# Ports 8080 and 8443 serve Frigate by IP, see the ReverseProxy route in appsettings.json.
ExecStart=$dotnet_path $target/$name.dll --urls http://+:80;https://+:443;http://+:8080;https://+:8443
Restart=on-failure
RestartSec=10

[Install]
WantedBy=multi-user.target
EOF

# The service has no login session, so without this rule polkit asks for a password when the Home page reboots or shuts down the hub.
# The multiple-sessions actions apply when somebody else is logged in, e.g. over SSH.
sudo tee "/etc/polkit-1/rules.d/50-$service.rules" > /dev/null <<EOF
polkit.addRule(function(action, subject) {
    if (subject.user == "$(id -un)" &&
        ["org.freedesktop.login1.reboot",
         "org.freedesktop.login1.reboot-multiple-sessions",
         "org.freedesktop.login1.power-off",
         "org.freedesktop.login1.power-off-multiple-sessions"].indexOf(action.id) >= 0) {
        return polkit.Result.YES;
    }
});
EOF

# After a short internet drop Tailscale can keep waiting on a dead connection, and the hub is unreachable away from home meanwhile.
# Linux gives up on such a connection after about 15 minutes by default; with 8 retries it takes about 100 seconds.
sysctl_file="/etc/sysctl.d/90-$service.conf"
sudo tee "$sysctl_file" > /dev/null <<EOF
net.ipv4.tcp_retries2 = 8
EOF
sudo sysctl -p "$sysctl_file"

sudo systemctl daemon-reload
sudo systemctl stop "$service" 2>/dev/null || true
rm -rf "$target"
mv "$staging" "$target"
sudo "/usr/local/sbin/$service-certificates" "$(id -gn)" "$service"
sudo systemctl enable --now "$service-certificates.timer"
sudo systemctl enable --now "$service-backup.timer"
sudo systemctl enable --now "$service"
systemctl status "$service" --no-pager

# Compare one of them on the device before trusting the certificate, see ReadMe.md.
echo "Certificate authority: http://home-management.local/home-management-ca.crt"
openssl x509 -in "$certificates/ca.crt" -noout -fingerprint -sha256
openssl x509 -in "$certificates/ca.crt" -noout -fingerprint -sha1
