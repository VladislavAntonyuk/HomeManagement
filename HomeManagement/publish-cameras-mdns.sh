#!/usr/bin/env bash
# Publishes cameras.home-management.local over mDNS with the hub's LAN address.
# Avahi publishes only the hub's own name, so the Frigate subdomain needs its own record.
# Run by the avahi-cameras systemd service, which install.sh writes.
#
# The address comes from the default route, not from `hostname -I`:
# with Frigate in Docker, the first address there is the bridge 172.17.0.1, which iOS and Linux clients cannot reach.
# The script exits when the address changes, and systemd starts it again with the new one.
set -u

name=cameras.home-management.local

lan_ip() {
    ip -4 route get 1.1.1.1 2>/dev/null | sed -n 's/.* src \([0-9.]*\).*/\1/p'
}

ip=$(lan_ip)
until [ -n "$ip" ]; do
    sleep 2
    ip=$(lan_ip)
done

avahi-publish-address -R "$name" "$ip" &
pid=$!
trap 'kill $pid 2>/dev/null' EXIT

while kill -0 "$pid" 2>/dev/null; do
    sleep 30
    [ "$(lan_ip)" = "$ip" ] || exit 0
done
exit 1
