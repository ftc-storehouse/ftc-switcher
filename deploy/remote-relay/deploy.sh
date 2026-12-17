#!/usr/bin/env bash
set -euo pipefail

PUBLIC_IP="${PUBLIC_IP:-$(curl -s4 --max-time 5 https://api.ipify.org || curl -s4 --max-time 5 https://ip.sb || true)}"
TURN_USER="${TURN_USER:-ftc}"
TURN_PASS="${TURN_PASS:-$(head -c 18 /dev/urandom | base64 | tr -dc 'A-Za-z0-9' | head -c 16)}"
FTC_SIGNAL_TOKEN="${FTC_SIGNAL_TOKEN:-$(head -c 24 /dev/urandom | base64 | tr -dc 'A-Za-z0-9' | head -c 24)}"

cat > .env <<EOF
PUBLIC_IP=${PUBLIC_IP}
TURN_USER=${TURN_USER}
TURN_PASS=${TURN_PASS}
FTC_SIGNAL_TOKEN=${FTC_SIGNAL_TOKEN}
EOF

docker compose up -d --build

echo ""
echo "============================================================"
echo "FTC Switcher 信令 + 国内 TURN 中继已启动！"
echo "请在 PC 端 FTC Switcher -> 手机远程控制中心填入以下参数："
echo "  信令地址 (Signaling): ws://${PUBLIC_IP}:8799/?token=${FTC_SIGNAL_TOKEN}"
echo "    (如已套 Nginx/Caddy 反代 HTTPS，请改用 wss://你的域名/?token=${FTC_SIGNAL_TOKEN})"
echo "  TURN 地址:            turn:${PUBLIC_IP}:3478"
echo "  TURN 账号:            ${TURN_USER}"
echo "  TURN 密码:            ${TURN_PASS}"
echo "放行防火墙端口：TCP 8799, UDP/TCP 3478, UDP 49152-49352"
echo "============================================================"
