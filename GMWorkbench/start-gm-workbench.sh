#!/usr/bin/env bash
# Start the GM workbench. No login password: the listener is forced to
# 127.0.0.1 and LAN access goes through the nginx reverse proxy, which
# restricts clients to the local network. Do not expose it directly.
set -euo pipefail
base=$(CDPATH= cd -- "$(dirname -- "$0")" && pwd)
export GM_WORKBENCH_GAME_ROOT="${GM_WORKBENCH_GAME_ROOT:-/opt/dnf100-cloud/game-11}"
export GM_WORKBENCH_PORT="${GM_WORKBENCH_PORT:-18081}"
if [ -x "$base/GMWorkbench" ]; then
  exec "$base/GMWorkbench"
elif [ -f "$base/GMWorkbench.dll" ]; then
  exec dotnet "$base/GMWorkbench.dll"
else
  echo "GMWorkbench binary not found in $base; build first: dotnet publish -c Release" >&2
  exit 1
fi
