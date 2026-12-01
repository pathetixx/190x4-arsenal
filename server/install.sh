#!/usr/bin/env bash
# Installs the 190x4 Arsenal catalog builder on the server (nginx locations are in nginx-direct.conf).
set -euo pipefail
cd "$(dirname "$0")"
install -d /usr/local/share/190x4-arsenal /var/www/html/arsenal/icons
install -m 755 arsenal-catalog.py /usr/local/sbin/190x4-arsenal-catalog
install -m 644 apps.json /usr/local/share/190x4-arsenal/apps.json
install -m 644 icons/*.png /var/www/html/arsenal/icons/
install -m 644 190x4-arsenal-catalog.service 190x4-arsenal-catalog.timer /etc/systemd/system/
systemctl daemon-reload
systemctl enable --now 190x4-arsenal-catalog.timer
