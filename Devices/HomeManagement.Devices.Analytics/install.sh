#!/usr/bin/env bash
# Installs the analytics device from ~/Projects/HomeManagement.Devices.Analytics.new as a systemd service.
# Run on the target by deploy.ps1. It is idempotent; the history database in ~/.local/share/HomeManagement.Analytics is kept.
set -euo pipefail

name=HomeManagement.Devices.Analytics
service=home-management-analytics
target="$HOME/Projects/$name"
staging="$target.new"

dotnet_path="$HOME/.dotnet/dotnet"
if [ ! -x "$dotnet_path" ]; then
    dotnet_path="$(command -v dotnet)"
fi

sudo tee "/etc/systemd/system/$service.service" > /dev/null <<EOF
[Unit]
Description=Home Management analytics device
After=network-online.target
Wants=network-online.target

[Service]
Type=notify
User=$(id -un)
WorkingDirectory=$target/
ExecStart=$dotnet_path $target/$name.dll
Restart=on-failure
RestartSec=10

[Install]
WantedBy=multi-user.target
EOF

sudo systemctl daemon-reload
# Stopping writes the readings still in memory.
sudo systemctl stop "$service" 2>/dev/null || true
rm -rf "$target"
mv "$staging" "$target"
chmod +x "$target/llm/setup-llm.sh"
sudo systemctl enable --now "$service"
systemctl status "$service" --no-pager
