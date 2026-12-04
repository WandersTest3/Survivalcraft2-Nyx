#!/bin/bash
set -e
export DEBIAN_FRONTEND=noninteractive
mkdir -p /opt/nyx-relay
echo "__RELAY_B64__" | base64 -d > /opt/nyx-relay/relay.js
if ! command -v node >/dev/null 2>&1 || [ "$(node -p 'process.versions.node.split(".")[0]')" -lt 18 ]; then
  curl -fsSL https://deb.nodesource.com/setup_22.x | bash -
  apt-get install -y nodejs
fi
cat > /etc/systemd/system/nyx-relay.service <<'UNIT'
[Unit]
Description=Nyx relay
After=network-online.target
Wants=network-online.target

[Service]
Environment=NYX_PORT=25570
Environment=NYX_DATA=/opt/nyx-relay/accounts.json
ExecStart=/usr/bin/node /opt/nyx-relay/relay.js
Restart=always
RestartSec=2

[Install]
WantedBy=multi-user.target
UNIT
iptables -I INPUT 1 -p tcp --dport 25570 -j ACCEPT || true
if command -v netfilter-persistent >/dev/null 2>&1; then netfilter-persistent save || true; else apt-get install -y iptables-persistent && netfilter-persistent save || true; fi
systemctl daemon-reload
systemctl enable --now nyx-relay
