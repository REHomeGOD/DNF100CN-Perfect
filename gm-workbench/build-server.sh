#!/usr/bin/env bash
set -euo pipefail

SRC_DIR="/opt/dnf100-src"
OUT_DIR="/opt/dnf100-cloud/game"
PATCH_DIR="/opt/dnf100-cloud/patches"
WORK_DIR="$(mktemp -d /tmp/dnf100-build.XXXXXX)"
trap 'rm -rf "$WORK_DIR"' EXIT

echo "[1/3] 複製源碼並套用 Linux 伺服器 / 原生檔案存檔 / 遠端登入 / GM 介面補丁..."
cp -a "$SRC_DIR/02-开发源码/精灵的诗歌" "$WORK_DIR/精灵的诗歌"
ln -s "$SRC_DIR/02-开发源码/MOD管理核心" "$WORK_DIR/MOD管理核心"
FR_DIR="$WORK_DIR/精灵的诗歌/src/FreshRoot"

cp -f "$PATCH_DIR/GmHttpHost.cs" "$FR_DIR/GmHttpHost.cs"
python3 "$PATCH_DIR/apply-patches.py" "$FR_DIR"

echo "[2/3] 編譯並發佈 FreshRoot (Release)..."
STAGE_DIR="$WORK_DIR/publish"
dotnet restore "$FR_DIR/FreshRoot.csproj" --source "$SRC_DIR/构建支持/离线包" --verbosity quiet
dotnet publish "$FR_DIR/FreshRoot.csproj" -c Release --no-restore -o "$STAGE_DIR" --verbosity minimal

echo "[3/3] 同步二進位檔案至 $OUT_DIR（保留 config.json / channel_info.etc / state / log）..."
mkdir -p "$OUT_DIR"
rsync -a --delete   --exclude 'config.json'   --exclude 'channel_info.etc'   --exclude 'state/'   --exclude 'log/'   "$STAGE_DIR/" "$OUT_DIR/"

echo "發佈完成：$OUT_DIR/FreshRoot.dll"
