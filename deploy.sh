#!/bin/bash
# 一键部署。改完代码跑这个，然后在游戏里按 F12 重载。
set -e

GAME="${SILKSONG_PATH:-/mnt/d/GAME/steamapps/common/Hollow Knight Silksong}"
PLUG="$GAME/BepInEx/plugins/weihua-SilkLedger"
ROOT="$(cd "$(dirname "$0")" && pwd)"

export PATH="$HOME/.dotnet:$PATH"
export DOTNET_CLI_TELEMETRY_OPTOUT=1

echo "== 编译 =="
dotnet build "$ROOT/contract/SilkLedger.Contract.csproj" -c Release -v q --nologo
dotnet build "$ROOT/host/SilkLedgerHost.csproj" -c Release -v q --nologo
dotnet build "$ROOT/module/SilkLedgerModule.csproj" -c Release -v q --nologo

mkdir -p "$PLUG/module" "$PLUG/data"

echo "== 部署 =="
# 宿主：只在游戏关闭时能覆盖
cp "$ROOT/host/bin/Release/netstandard2.1/SilkLedger.dll" "$PLUG/SilkLedger.dll.new" 2>/dev/null || true
if mv -f "$PLUG/SilkLedger.dll.new" "$PLUG/SilkLedger.dll" 2>/dev/null; then
  echo "  宿主已更新（需重启游戏一次生效）"
else
  echo "  ⚠ 宿主被占用，跳过（游戏在跑时正常）"
fi

# 接口：两边共用。被占用就跳过（接口没改时无需更新）
cp "$ROOT/contract/bin/Release/netstandard2.1/SilkLedger.Contract.dll" \
   "$PLUG/SilkLedger.Contract.dll.new" 2>/dev/null || true
mv -f "$PLUG/SilkLedger.Contract.dll.new" "$PLUG/SilkLedger.Contract.dll" 2>/dev/null \
   || echo "  Contract 被占用，跳过"

# 模块：写到临时名再原子替换。
# Windows 上正在被 Mono 加载的 DLL 不能直接覆盖，
# 但可以 rename（目标文件会被延迟删除）。
SRC="$ROOT/module/bin/Release/netstandard2.1/SilkLedgerModule.dll"
cp "$SRC" "$PLUG/module/.staging.dll"
if mv -f "$PLUG/module/.staging.dll" "$PLUG/module/SilkLedgerModule.dll" 2>/dev/null; then
  echo "  模块已更新 → 游戏内按 F12 重载"
else
  cp "$SRC" "$PLUG/module/SilkLedgerModule.next.dll"
  echo "  ⚠ 模块被占用，新版本在 SilkLedgerModule.next.dll"
fi

# 数据
cp "$ROOT/data/"*.json "$PLUG/data/" 2>/dev/null || true

# 清理旧的重载副本，只留最近 2 个（文件被占用时删不掉，忽略失败）
cd "$PLUG/module" 2>/dev/null && ls -t SilkLedgerModule.*.dll 2>/dev/null | tail -n +3 | xargs -r rm -f 2>/dev/null || true
cd - >/dev/null

echo "== 完成 =="
date '+%H:%M:%S'
