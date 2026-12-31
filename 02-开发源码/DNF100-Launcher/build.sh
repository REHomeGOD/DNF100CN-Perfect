#!/bin/bash
# 編譯 DNF100 登入器（插件版，明文伺服器位址）。
#   bash build.sh
#     1. 用 plugins/ 內源碼重編 DnfIme.dll、DnfRapid.dll、DnfNoWeb.dll、DnfVending.dll、DnfAntonRaid.dll、DnfCompanion.dll、RapidInputHelper.exe
#     2. dotnet publish 編譯登入器並嵌入這些插件
#     3. 整理 out/DNF100-Launcher/（含 DnfDebug/ 與說明），壓成 out/DNF100-Launcher.zip
#
# 伺服器 IP / Port 在 MainForm.cs 的 Endpoint 類別（DefaultServerIp、
# DefaultChannelPort、DefaultAuthPort），編譯前請改成自己的伺服器。
#
# 選擇性上傳：預設只在本機產生 out/DNF100-Launcher.zip，不上傳任何地方。
# 若要在編譯後把 zip 複製到其他主機，請自行設定環境變數（不會寫死在腳本內）：
#   LAUNCHER_UPLOAD_DEST   scp 目的地，例如 user@host:/path/to/dir/
#   LAUNCHER_UPLOAD_KEY    （可選）scp 使用的 SSH 私鑰路徑
#   例：LAUNCHER_UPLOAD_DEST=user@host:/path/to/dir/ bash build.sh
set -e
cd "$(dirname "$0")"
export DOTNET_CLI_TELEMETRY_OPTOUT=1

G=/usr/lib/gcc/x86_64-w64-mingw32/12-posix
FLAGS="--target=x86_64-w64-windows-gnu -isystem $G/include/c++ -isystem $G/include/c++/x86_64-w64-mingw32 -B$G -L$G -O2 -std=c++17 -fms-extensions -municode -DUNICODE -D_UNICODE -static"
clang++ $FLAGS -shared -o DnfIme.dll plugins/DnfIme/DnfIme.cpp -limm32 -luser32
clang++ $FLAGS -shared -o DnfRapid.dll plugins/DnfRapid/DnfRapid.cpp plugins/DnfRapid/RapidInputHelper.cpp -limm32 -luser32 -lgdi32
clang++ $FLAGS -shared -o DnfNoWeb.dll plugins/DnfNoWeb/DnfNoWeb.cpp -luser32
clang++ $FLAGS -shared -o DnfVending.dll plugins/DnfVending/DnfVending.cpp -luser32
clang++ $FLAGS -shared -o DnfAntonRaid.dll plugins/DnfAntonRaid/DnfAntonRaid.cpp -luser32
clang++ $FLAGS -o RapidInputHelper.exe plugins/DnfRapid/RapidInputHelper.cpp -luser32 -Wl,--subsystem,windows
x86_64-w64-mingw32-g++ -shared -O2 -static -Wl,--image-base,0x202600000 -o DnfCompanion.dll plugins/DnfCompanion/DnfCompanion.cpp plugins/DnfCompanion/DnfCompanion.def
echo "插件已重編：DnfIme.dll DnfRapid.dll DnfNoWeb.dll DnfVending.dll DnfAntonRaid.dll DnfCompanion.dll RapidInputHelper.exe"

mkdir -p out
dotnet publish DNF100-Launcher.csproj -c Release -r win-x64 --self-contained true \
  -p:PublishSingleFile=true -p:EnableCompressionInSingleFile=true -o out

STAGE=out/DNF100-Launcher
rm -rf "$STAGE" out/DNF100-Launcher.zip
mkdir -p "$STAGE/DnfDebug"
cp -f out/DNF100-Launcher.exe "$STAGE/DNF100-Launcher.exe"
cp -f DnfIme.dll DnfRapid.dll DnfNoWeb.dll DnfVending.dll DnfAntonRaid.dll DnfCompanion.dll RapidInputHelper.exe "$STAGE/DnfDebug/"
cp -f plugins/DnfRapid/dnfrapid.ini "$STAGE/DnfDebug/dnfrapid.ini"
cp -f 使用說明.txt 插件說明.txt "$STAGE/"
# 成品只保留資料夾與 zip，不在 out/ 留下散落檔案
find out -mindepth 1 -maxdepth 1 ! -name DNF100-Launcher -exec rm -rf {} +
( cd out && zip -r -X DNF100-Launcher.zip DNF100-Launcher )
echo "已產生 out/DNF100-Launcher.zip"
unzip -l out/DNF100-Launcher.zip

if [ -n "${LAUNCHER_UPLOAD_DEST:-}" ]; then
  SCP_OPTS=(-o StrictHostKeyChecking=no -o BatchMode=yes)
  if [ -n "${LAUNCHER_UPLOAD_KEY:-}" ]; then SCP_OPTS+=(-i "$LAUNCHER_UPLOAD_KEY"); fi
  scp "${SCP_OPTS[@]}" out/DNF100-Launcher.zip "$LAUNCHER_UPLOAD_DEST"
  echo "已上傳 out/DNF100-Launcher.zip 到 $LAUNCHER_UPLOAD_DEST"
else
  echo "未設定 LAUNCHER_UPLOAD_DEST，不上傳。"
fi
