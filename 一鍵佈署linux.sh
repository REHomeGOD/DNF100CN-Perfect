#!/usr/bin/env bash
# DNF100CN 一鍵佈署（Linux）：檢查環境 → 輸入 IP → 編譯 → 部署成系統服務。
# 用法：sudo bash 一鍵佈署linux.sh
# 重新執行即為更新：只換程式，角色存檔（server/state）與設定保留。
# 可用環境變數略過詢問：SERVER_IP、GM_IP；部署位置 DNF100_DIR（預設 /opt/dnf100）。
set -euo pipefail

ROOT="$(cd -- "$(dirname -- "${BASH_SOURCE[0]}")" && pwd)"
DIR="${DNF100_DIR:-/opt/dnf100}"
SERVER_DIR="$DIR/server"
GM_DIR="$DIR/gm"
RUN_USER=dnf100
SVC_GAME=dnf100-server.service
SVC_GM=dnf100-gm.service
GAME_PORTS=(5052 7001 10019 20181)
GAME_RANGE=20000-20999          # 其他頻道從 20000 起依序使用
GM_PORT=18081
CHANNEL_PORT=18082              # 遊戲服與工作台之間，只綁本機
DOTNET_URL=https://dot.net/v1/dotnet-install.sh
SRC="$ROOT/02-开发源码/精灵的诗歌/src/FreshRoot/FreshRoot.csproj"
GM_SRC="$ROOT/GMWorkbench/GMWorkbench.csproj"

say()  { printf '\n\033[1;36m%s\033[0m\n' "$*"; }
fail() { printf '\n\033[1;31m[失敗] %s\033[0m\n' "$*" >&2; exit 1; }

[ "$(id -u)" -eq 0 ] || fail "請用 root 執行：sudo bash \"$0\""
[ -f "$SRC" ] && [ -f "$GM_SRC" ] || fail "找不到源碼，請把腳本留在完整的源碼根目錄。"
[[ "$DIR" =~ ^/[A-Za-z0-9._/-]+$ ]] || fail "部署位置只能用英文、數字與 . _ - ：$DIR"

# ---------- 1. 環境 ----------
have() { command -v "$1" >/dev/null 2>&1; }

find_dotnet() {
    local d
    for d in "$(command -v dotnet || true)" "$DIR/dotnet/dotnet" /usr/share/dotnet/dotnet /usr/lib/dotnet/dotnet; do
        [ -n "$d" ] && [ -x "$d" ] || continue
        d="$(readlink -f "$d")"
        case "$d" in /root/*|/home/*) continue ;; esac   # 服務帳號讀不到家目錄
        if "$d" --list-sdks 2>/dev/null | grep -qE '^10\.0\.[0-9]+ '; then echo "$d"; return 0; fi
    done
    return 1
}
has_icu() { ldconfig -p 2>/dev/null | grep -q 'libicuuc\.so'; }

MISSING=()
check_env() {
    MISSING=()
    DOTNET="$(find_dotnet || true)"
    [ -d /run/systemd/system ] && have systemctl || MISSING+=("systemd（系統服務管理）")
    have curl || MISSING+=("curl")
    have tar  || MISSING+=("tar")
    have ss && have ip || MISSING+=("iproute2（ss、ip 指令）")
    have nft  || MISSING+=("nftables（擋外部連線）")
    has_icu   || MISSING+=("libicu（.NET 語系元件）")
    [ -n "$DOTNET" ] || MISSING+=(".NET 10 SDK")
}

install_packages() {
    if have apt-get; then
        export DEBIAN_FRONTEND=noninteractive
        apt-get update -q || true
        local icu; icu="$(apt-cache search --names-only '^libicu[0-9]+$' | awk '{print $1}' | sort -V | tail -1)"
        apt-get install -y -q ca-certificates curl tar iproute2 nftables ${icu:+"$icu"} || true
    elif have dnf; then dnf install -y ca-certificates curl tar iproute nftables libicu || true
    elif have yum; then yum install -y ca-certificates curl tar iproute nftables libicu || true
    elif have zypper; then zypper -n install ca-certificates curl tar iproute2 nftables libicu || true
    elif have pacman; then pacman -Sy --needed --noconfirm ca-certificates curl tar iproute2 nftables icu || true
    else echo "不認得這個發行版的套件管理工具，略過自動安裝。"
    fi
}
install_dotnet() {
    have curl || return 0
    local tmp; tmp="$(mktemp)"
    if curl -fsSL --retry 3 "$DOTNET_URL" -o "$tmp"; then
        bash "$tmp" --channel 10.0 --install-dir "$DIR/dotnet" --no-path || true
    fi
    rm -f "$tmp"
}

say "[1/4] 檢查編譯環境"
check_env
if [ "${#MISSING[@]}" -gt 0 ]; then
    printf '缺少：\n'; printf '  - %s\n' "${MISSING[@]}"
    echo "嘗試自動下載安裝..."
    # 只缺 .NET 時不動系統套件
    if [ -n "$DOTNET" ] || [ "${#MISSING[@]}" -gt 1 ]; then install_packages; fi
    [ -n "$DOTNET" ] || install_dotnet
    check_env
    if [ "${#MISSING[@]}" -gt 0 ]; then
        printf '\n\033[1;31m[失敗] 仍缺少下列工具，請手動安裝後重新執行：\033[0m\n' >&2
        printf '  - %s\n' "${MISSING[@]}" >&2
        echo "  .NET 10 SDK 下載：https://dotnet.microsoft.com/download/dotnet/10.0" >&2
        exit 1
    fi
fi
echo "環境符合，.NET SDK：$("$DOTNET" --list-sdks | grep -E '^10\.0\.' | tail -1 | cut -d' ' -f1)"

# 被其他程式占用的埠先擋下，避免蓋到既有的伺服器。
check_ports() {
    local p busy=()
    if ! systemctl is-active --quiet "$SVC_GAME"; then
        for p in "${GAME_PORTS[@]}" "$CHANNEL_PORT"; do
            [ -z "$(ss -Hltn "sport = :$p")" ] || busy+=("$p")
        done
    fi
    if ! systemctl is-active --quiet "$SVC_GM"; then
        [ -z "$(ss -Hltn "sport = :$GM_PORT")" ] || busy+=("$GM_PORT")
    fi
    [ "${#busy[@]}" -eq 0 ] || fail "這些埠已被其他程式占用：${busy[*]}。請先停掉原本的伺服器再執行（ss -ltnp 可查是誰）。"
}
check_ports

# ---------- 2. 輸入 IP ----------
valid_ip() {
    local o
    [[ "$1" =~ ^(0|[1-9][0-9]{0,2})\.(0|[1-9][0-9]{0,2})\.(0|[1-9][0-9]{0,2})\.(0|[1-9][0-9]{0,2})$ ]] || return 1
    for o in "${BASH_REMATCH[@]:1}"; do [ "$o" -le 255 ] || return 1; done
}
server_ip_ok() {
    valid_ip "$1" || { echo "格式不對，請輸入 IPv4，例如 127.0.0.1 或 203.0.113.10。"; return 1; }
    [[ "$1" == 127.0.0.1 || ! "$1" =~ ^(0|127|22[4-9]|2[3-5][0-9])\. ]] || { echo "這個 IP 不能用來部署。"; return 1; }
}
lan_cidr() { ip -o -4 addr show | awk -v ip="$1" '{split($4,a,"/"); if (a[1]==ip) {print $4; exit}}'; }
gm_ip_ok() {
    valid_ip "$1" || { echo "格式不對，請輸入 IPv4，例如 127.0.0.1 或 192.168.1.10。"; return 1; }
    [ "$1" != 127.0.0.1 ] || return 0
    [[ "$1" =~ ^(10\.|192\.168\.|172\.(1[6-9]|2[0-9]|3[01])\.) ]] || { echo "工作台沒有密碼，只能用 127.0.0.1 或區網 IP（10.x、172.16-31.x、192.168.x）。"; return 1; }
    [ -n "$(lan_cidr "$1")" ] || { echo "這台主機沒有 $1 這個 IP。"; return 1; }
}
ask_ip() { # 變數名 檢查函式 提示
    local -n out="$1"
    if [ -n "${out:-}" ]; then "$2" "$out" || fail "$1=$out 不能使用。"; return; fi
    while :; do
        read -rp "$3" out || fail "沒有收到輸入。"
        out="${out//[[:space:]]/}"; out="${out:-127.0.0.1}"
        if "$2" "$out"; then return; fi
    done
}

say "[2/4] 設定 IP"
echo "本機 IPv4："; ip -o -4 addr show | awk '{split($4,a,"/"); print "  " a[1] "（" $2 "）"}'
echo
echo "伺服器 IP 是玩家連線用的位址。只在本機玩填 127.0.0.1；開放外網填對外 IP。"
SERVER_IP="${SERVER_IP:-}"; ask_ip SERVER_IP server_ip_ok "伺服器 IP [127.0.0.1]："
echo
echo "GM 工作台沒有密碼，只開放本機與同網段，外部連線會封鎖。"
GM_IP="${GM_IP:-}"; ask_ip GM_IP gm_ip_ok "GM 工作台區網 IP [127.0.0.1]："

# ---------- 3. 編譯 ----------
say "[3/4] 編譯（第一次約需幾分鐘）"
STAGE="$(mktemp -d)"; trap 'rm -rf "$STAGE"' EXIT
export DOTNET_CLI_TELEMETRY_OPTOUT=1 DOTNET_NOLOGO=1 MSBUILDDISABLENODEREUSE=1
export DOTNET_ROOT="$(dirname "$DOTNET")"
build() { # 專案 輸出 名稱 [其他參數]
    local proj="$1" out="$2" name="$3"; shift 3
    echo "編譯$name..."
    (cd "$ROOT" && "$DOTNET" publish "$proj" -c Release -o "$out" --nologo -v minimal \
        -p:NuGetAudit=false -p:UseSharedCompilation=false "$@") || fail "$name 編譯失敗，尚未改動已部署的版本。"
}
build "$SRC" "$STAGE/server" 伺服器 -p:CN100Shortcuts=true
build "$GM_SRC" "$STAGE/gm" "GM 工作台"
[ -f "$STAGE/server/FreshRoot.dll" ] && [ -f "$STAGE/gm/GMWorkbench.dll" ] || fail "編譯結果不完整。"

# ---------- 4. 部署 ----------
say "[4/4] 部署到 $DIR"
id "$RUN_USER" >/dev/null 2>&1 || useradd --system --home-dir "$DIR" --shell "$(command -v nologin || echo /bin/false)" "$RUN_USER"
for s in "$SVC_GM" "$SVC_GAME"; do
    if systemctl is-active --quiet "$s"; then systemctl stop "$s"; fi
done
mkdir -p "$SERVER_DIR/state" "$SERVER_DIR/log" "$GM_DIR"
if [ -f "$SERVER_DIR/state/store.json" ]; then     # 更新前的存檔，只留最近一份
    rm -rf "$DIR/state-backup"; cp -a "$SERVER_DIR/state" "$DIR/state-backup"
    echo "更新前存檔已備份到 $DIR/state-backup"
fi
rm -f "$STAGE/server/config.json" "$STAGE/gm/config.json"
cp -r "$STAGE/server/." "$SERVER_DIR/"
cp -r "$STAGE/gm/." "$GM_DIR/"
[ -f "$SERVER_DIR/channel_info.etc" ] || cp "$ROOT/构建支持/部署/channel_info.etc" "$SERVER_DIR/"
[ -f "$SERVER_DIR/CN100.Items.gz" ] || cp "$ROOT/构建支持/内嵌资源/CN100.Items.gz" "$SERVER_DIR/"
if [ -f "$SERVER_DIR/config.json" ]; then
    grep -qi '"PublicAddress"' "$SERVER_DIR/config.json" || fail "$SERVER_DIR/config.json 缺少 PublicAddress，請修正後重試。"
    sed -i -E "s/(\"PublicAddress\"[[:space:]]*:[[:space:]]*)\"[^\"]*\"/\1\"$SERVER_IP\"/I" "$SERVER_DIR/config.json"
else
    printf '{\n  "PublicAddress": "%s"\n}\n' "$SERVER_IP" > "$SERVER_DIR/config.json"
fi
printf '{"GameRoot":"%s","Port":%s,"Bind":"%s"}\n' "$SERVER_DIR" "$GM_PORT" "$GM_IP" > "$GM_DIR/config.json"

# 自己的 nftables 表，不動主機原有規則；工作台每次啟動前都會重新載入。
NFT="$(command -v nft)"
CIDR="$(lan_cidr "$GM_IP")"
{
    echo "table inet dnf100"
    echo "delete table inet dnf100"
    echo "table inet dnf100 {"
    echo "    chain input {"
    echo "        type filter hook input priority -10; policy accept;"
    echo "        iifname \"lo\" accept"
    [ "$GM_IP" = 127.0.0.1 ] || echo "        ip saddr $CIDR tcp dport $GM_PORT accept"
    echo "        tcp dport $GM_PORT drop"
    if [ "$SERVER_IP" = 127.0.0.1 ]; then
        echo "        tcp dport { $(IFS=,; echo "${GAME_PORTS[*]}") } drop"
        echo "        tcp dport $GAME_RANGE drop"
    fi
    echo "    }"
    echo "}"
} > "$DIR/firewall.nft"

unit() { # 檔名 說明 程式 目錄 之後啟動
    cat > "/etc/systemd/system/$1" <<U
[Unit]
Description=$2
After=network-online.target $5
Wants=network-online.target

[Service]
Type=simple
User=$RUN_USER
Group=$RUN_USER
WorkingDirectory=$4
Environment=DOTNET_ROOT=$DOTNET_ROOT
ExecStartPre=+$NFT -f $DIR/firewall.nft
ExecStart=$DOTNET $3
Restart=on-failure
RestartSec=5
TimeoutStopSec=30
LimitNOFILE=65535
UMask=0077
NoNewPrivileges=true

[Install]
WantedBy=multi-user.target
U
}
unit "$SVC_GAME" "DNF100CN game server" "$SERVER_DIR/FreshRoot.dll run --root $SERVER_DIR" "$SERVER_DIR" ""
unit "$SVC_GM" "DNF100CN GM workbench" "$GM_DIR/GMWorkbench.dll" "$GM_DIR" "$SVC_GAME"
chown -R "$RUN_USER:$RUN_USER" "$SERVER_DIR" "$GM_DIR"
chmod 600 "$SERVER_DIR/config.json"

# 主機若開著 ufw／firewalld，替玩家連線放行。
if have ufw && ufw status 2>/dev/null | grep -q '^Status: active'; then
    if [ "$SERVER_IP" != 127.0.0.1 ]; then
        for p in "${GAME_PORTS[@]}" "${GAME_RANGE/-/:}"; do ufw allow "$p/tcp" >/dev/null; done
    fi
    [ "$GM_IP" = 127.0.0.1 ] || ufw allow from "$CIDR" to any port "$GM_PORT" proto tcp >/dev/null
elif have firewall-cmd && firewall-cmd --state >/dev/null 2>&1; then
    if [ "$SERVER_IP" != 127.0.0.1 ]; then
        for p in "${GAME_PORTS[@]}" "$GAME_RANGE"; do firewall-cmd -q --permanent --add-port="$p/tcp"; done
    fi
    [ "$GM_IP" = 127.0.0.1 ] || firewall-cmd -q --permanent --add-rich-rule="rule family=ipv4 source address=$CIDR port port=$GM_PORT protocol=tcp accept"
    firewall-cmd -q --reload
fi

systemctl daemon-reload
systemctl enable --quiet "$SVC_GAME" "$SVC_GM"
systemctl start "$SVC_GAME" "$SVC_GM" || true

echo "等待啟動..."
healthy() {
    local p
    for p in "${GAME_PORTS[@]}"; do [ -n "$(ss -Hltn "sport = :$p")" ] || return 1; done
    curl -fsS --noproxy '*' -m 3 "http://$GM_IP:$GM_PORT/healthz" >/dev/null 2>&1
}
ok=0
for _ in $(seq 1 45); do if healthy; then ok=1; break; fi; sleep 1; done
[ "$ok" -eq 1 ] || fail "程式已安裝，但沒有正常啟動。查看原因：journalctl -u $SVC_GAME -u $SVC_GM -n 50 --no-pager"

cat <<U

════════════════════════════════════════
  已部署成功
════════════════════════════════════════
伺服器 IP ：$SERVER_IP
GM 工作台 ：http://$GM_IP:$GM_PORT
部署位置  ：$DIR

【簡單使用說明】
1. 把登入器的伺服器 IP 改成 $SERVER_IP（02-开发源码/DNF100-Launcher/MainForm.cs 的 DefaultServerIp）。
2. 在登入器註冊帳號，或在 GM 工作台「快速建立帳號」。
3. GM 工作台沒有密碼，只有本機與同網段能開，不要在路由器轉發 $GM_PORT。
4. 已設為開機自動啟動。常用指令：
     重啟  systemctl restart $SVC_GAME
     停止  systemctl stop $SVC_GM $SVC_GAME
     日誌  journalctl -u $SVC_GAME -f
5. 角色存檔在 $SERVER_DIR/state，請定期備份。重新執行本腳本就是更新，存檔會保留。
U
if [ "$SERVER_IP" != 127.0.0.1 ]; then
    echo "6. 外網連線：路由器或雲端安全群組要放行 TCP ${GAME_PORTS[*]} 與 $GAME_RANGE。"
fi
if [ ! -f "$SERVER_DIR/state/mod-manifest.json" ]; then
    echo "※ 尚未放入 MOD 清單，智能隊友、作品禮盒等 MOD 功能不會啟用。"
    echo "   有清單的話放到 $SERVER_DIR/state/mod-manifest.json 再重啟。"
fi
