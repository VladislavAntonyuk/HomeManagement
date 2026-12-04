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

sudo tee "/etc/systemd/system/$service.service" > /dev/null <<EOF
[Unit]
Description=Home Management hub
After=network-online.target
Wants=network-online.target

[Service]
Type=simple
User=$(id -un)
Group=$(id -gn)
# Port 80 without running as root.
AmbientCapabilities=CAP_NET_BIND_SERVICE
WorkingDirectory=$target/
ExecStart=$dotnet_path $target/$name.dll --urls http://+:80
Restart=on-failure
RestartSec=10

[Install]
WantedBy=multi-user.target
EOF

# Publishes cameras.home-management.local for the Frigate UI; see publish-cameras-mdns.sh.
if ! command -v avahi-publish-address > /dev/null; then
    sudo apt-get update
    sudo apt-get install -y avahi-utils
fi
sudo install -m 755 "$staging/publish-cameras-mdns.sh" /usr/local/bin/publish-cameras-mdns.sh

sudo tee /etc/systemd/system/avahi-cameras.service > /dev/null <<EOF
[Unit]
Description=Publish cameras.home-management.local mDNS record
After=avahi-daemon.service network-online.target
Wants=network-online.target
Requires=avahi-daemon.service

[Service]
Type=simple
ExecStart=/usr/local/bin/publish-cameras-mdns.sh
Restart=always
RestartSec=3

[Install]
WantedBy=multi-user.target
EOF

sudo systemctl daemon-reload
sudo systemctl enable avahi-cameras
sudo systemctl restart avahi-cameras
sudo systemctl stop "$service" 2>/dev/null || true
rm -rf "$target"
mv "$staging" "$target"
sudo systemctl enable --now "$service"
systemctl status "$service" --no-pager
systemctl status avahi-cameras --no-pager
