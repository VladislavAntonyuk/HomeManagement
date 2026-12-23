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
# Port 8080 serves Frigate by IP, see the ReverseProxy route in appsettings.json.
ExecStart=$dotnet_path $target/$name.dll --urls http://+:80;http://+:8080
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

sudo systemctl daemon-reload
sudo systemctl stop "$service" 2>/dev/null || true
rm -rf "$target"
mv "$staging" "$target"
sudo systemctl enable --now "$service"
systemctl status "$service" --no-pager
