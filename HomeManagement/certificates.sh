#!/usr/bin/env bash
# Issues the hub's HTTPS certificate from a private home certificate authority (CA), which phones and PCs trust once by hand.
# install.sh copies it to /usr/local/sbin and runs it as root; a systemd timer repeats it daily.
# It changes nothing while the certificate covers the current addresses and is not about to expire.
# Usage: certificates.sh <group that may read the certificate key> <service to restart after a renewal>
set -euo pipefail

group="$1"
service="$2"
directory="${CERTIFICATE_DIRECTORY:-/etc/home-management}"
host="${CERTIFICATE_HOST:-home-management.local}"

# iOS accepts at most 825 days from a CA installed by hand.
ca_days=3650
certificate_days=397
renew_before_days=30

ca_key="$directory/ca.key"
ca="$directory/ca.crt"
key="$directory/hub.key"
certificate="$directory/hub.crt"

# IPv4 addresses of the machine: the LAN and Tailscale, not the networks of Docker.
read -ra addresses <<< "${CERTIFICATE_ADDRESSES:-$(ip -4 -o address show scope global | awk '$2 !~ /^(docker|br-|veth)/ { sub(/\/.*/, "", $4); print $4 }' | sort -u | xargs)}"

umask 077
mkdir -p "$directory"
chmod 755 "$directory"

work="$(mktemp -d)"
trap 'rm -rf "$work"' EXIT

if [ ! -f "$ca_key" ] || [ ! -f "$ca" ]; then
    # Never replace half of a CA: every device would have to trust the new one.
    if [ -f "$ca_key" ] || [ -f "$ca" ]; then
        echo "Only one of $ca_key and $ca exists. Restore the other one, or delete both to start with a new CA." >&2
        exit 1
    fi

    # The constraints limit what a stolen CA key is good for: only .local names and private addresses, never a public site.
    cat > "$work/ca.cnf" <<EOF
[req]
prompt = no
distinguished_name = name
x509_extensions = extensions
[name]
CN = Home Management CA
[extensions]
basicConstraints = critical, CA:TRUE, pathlen:0
keyUsage = critical, keyCertSign, cRLSign
subjectKeyIdentifier = hash
nameConstraints = critical, @constraints
[constraints]
permitted;DNS.1 = local
permitted;IP.1 = 192.168.0.0/255.255.0.0
permitted;IP.2 = 10.0.0.0/255.0.0.0
permitted;IP.3 = 172.16.0.0/255.240.0.0
permitted;IP.4 = 100.64.0.0/255.192.0.0
EOF
    openssl ecparam -name prime256v1 -genkey -noout -out "$work/ca.key"
    openssl req -x509 -new -sha256 -days "$ca_days" -config "$work/ca.cnf" -key "$work/ca.key" -out "$work/ca.crt"
    install -m 600 "$work/ca.key" "$ca_key"
    install -m 644 "$work/ca.crt" "$ca"
    echo "Created a new certificate authority."
fi

is_current() {
    [ -f "$key" ] && [ -f "$certificate" ] || return 1
    openssl x509 -in "$certificate" -noout -checkend $((renew_before_days * 86400)) > /dev/null || return 1
    openssl verify -CAfile "$ca" -verify_hostname "$host" "$certificate" > /dev/null 2>&1 || return 1
    local address
    for address in "${addresses[@]}"; do
        openssl verify -CAfile "$ca" -verify_ip "$address" "$certificate" > /dev/null 2>&1 || return 1
    done
}

if is_current; then
    echo "The certificate is up to date."
    exit 0
fi

names="DNS:$host"
for address in "${addresses[@]}"; do
    names+=", IP:$address"
done

cat > "$work/hub.cnf" <<EOF
[req]
prompt = no
distinguished_name = name
[name]
CN = $host
[extensions]
basicConstraints = critical, CA:FALSE
keyUsage = critical, digitalSignature
extendedKeyUsage = serverAuth
subjectKeyIdentifier = hash
authorityKeyIdentifier = keyid
subjectAltName = $names
EOF
openssl ecparam -name prime256v1 -genkey -noout -out "$work/hub.key"
openssl req -new -sha256 -config "$work/hub.cnf" -key "$work/hub.key" -out "$work/hub.csr"
openssl x509 -req -sha256 -days "$certificate_days" -in "$work/hub.csr" -CA "$ca" -CAkey "$ca_key" -set_serial "0x$(openssl rand -hex 16)" \
    -extfile "$work/hub.cnf" -extensions extensions -out "$work/hub.crt"
openssl verify -CAfile "$ca" "$work/hub.crt" > /dev/null

install -m 640 -g "$group" "$work/hub.key" "$key"
install -m 644 "$work/hub.crt" "$certificate"
echo "Issued a certificate for $names."

# The hub reads the certificate only at start. Does nothing when the service is not running, e.g. during the installation.
systemctl try-restart "$service"
