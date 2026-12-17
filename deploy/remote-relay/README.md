# FTC Switcher 一键自建信令 + 国内 TURN 中继部署模板

用于支撑四级路由中的 **Tier 3（WebRTC ICE/STUN UDP P2P 打洞 + 国内 TURN 自动中继）**，可在任意 1C1G / 2C2G 国内轻量应用服务器（阿里云 / 腾讯云 / 华为云）上 **30 秒一键启动**，总内存占用 < 40 MB。

## 快速部署

```bash
chmod +x deploy.sh
./deploy.sh
```

脚本会自动检测公网 IP、生成随机信令 Token 与 TURN 密码，并拉起：
1. **`ftc-signal`**（零外部依赖 Node.js 信令服务，仅 ~12 MB RAM）：负责 Ed25519 校验后的 ICE 候选交换与极端网络信令兜底。
2. **`ftc-turn`**（`coturn` 国内中继节点）：UDP 打洞遇对称型 NAT 失败时，PC 与 Android 端自动无感切到 TURN 中继，延迟通常 25~55ms。

## 防火墙放行端口
- `TCP 8799`：信令 WebSocket（建议前置 Caddy / Nginx 升级为 `wss://` 443）
- `UDP/TCP 3478`：STUN / TURN 入口
- `UDP 49152-49352`：TURN 媒体中继端口段
