#!/usr/bin/env bash
# Installs the Matter plug device from ~/Projects/HomeManagement.Devices.MatterPlug.new as a systemd service.
# Run on the target by deploy.ps1. It is idempotent.
set -euo pipefail

name=HomeManagement.Devices.MatterPlug
service=home-management-matter-plug
target="$HOME/Projects/$name"
staging="$target.new"

dotnet_path="$HOME/.dotnet/dotnet"
if [ ! -x "$dotnet_path" ]; then
    dotnet_path="$(command -v dotnet)"
fi

# The Tuya plug agent it replaced has the same device id, and two agents with one id keep disconnecting each other from the broker.
replaced=home-management-tuya-plug
if [ -f "/etc/systemd/system/$replaced.service" ]; then
    sudo systemctl disable --now "$replaced"
    sudo rm "/etc/systemd/system/$replaced.service"
fi

sudo tee "/etc/systemd/system/$service.service" > /dev/null <<EOF
[Unit]
Description=Home Management Matter plug device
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
sudo systemctl stop "$service" 2>/dev/null || true
rm -rf "$target"
mv "$staging" "$target"
sudo systemctl enable --now "$service"
systemctl status "$service" --no-pager
