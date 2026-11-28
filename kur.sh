#!/usr/bin/env bash
# Kahve Cards sunucusu — Hetzner'da tek komutla kurulum / güncelleme:
#   curl -fsSL https://raw.githubusercontent.com/mh2jj4gn6n-droid/kahvecards-server/main/kur.sh | bash
set -euo pipefail
REPO="https://github.com/mh2jj4gn6n-droid/kahvecards-server.git"
DIR=/opt/kahvecards
SUDO=""; [ "$(id -u)" -ne 0 ] && SUDO="sudo"

echo "== 1/4 Docker =="
if ! command -v docker >/dev/null 2>&1; then
  curl -fsSL https://get.docker.com | $SUDO sh
fi
$SUDO systemctl enable --now docker >/dev/null 2>&1 || true

echo "== 2/4 Kod =="
if [ -d "$DIR/.git" ]; then $SUDO git -C "$DIR" pull --ff-only; else $SUDO git clone "$REPO" "$DIR"; fi
cd "$DIR"

echo "== 3/4 Adres =="
IP=$(curl -fsS4 https://api.ipify.org || hostname -I | awk '{print $1}')
DOMAIN="${DOMAIN:-$(echo "$IP" | tr . -).sslip.io}"
echo "DOMAIN=$DOMAIN" | $SUDO tee .env >/dev/null
if command -v ufw >/dev/null 2>&1 && $SUDO ufw status | grep -q active; then $SUDO ufw allow 80/tcp; $SUDO ufw allow 443/tcp; fi

echo "== 4/4 Derle, test et, başlat (ilk seferde birkaç dakika) =="
$SUDO docker compose up -d --build

echo
echo "Hazır:  https://$DOMAIN/health"
echo "Oyun adresi (Claude'a bunu gönder):  wss://$DOMAIN/ws"
