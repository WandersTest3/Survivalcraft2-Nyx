#!/bin/bash
cd "$(dirname "$0")"
B64=$(base64 -w0 relay.js)
sed "s|__RELAY_B64__|$B64|" cloud-init.template.sh > cloud-init.sh
