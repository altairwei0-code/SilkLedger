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

# 接口：两边共用
cp "$ROOT/contract/bin/Release/netstandard2.1/SilkLedger.Contract.dll" "$PLUG/"

# 模块：每次都能覆盖
cp "$ROOT/module/bin/Release/netstandard2.1/SilkLedgerModule.dll" "$PLUG/module/SilkLedgerModule.dll"
echo "  模块已更新 → 游戏内按 F12 重载"

# 数据
cp "$ROOT/data/"*.json "$PLUG/data/" 2>/dev/null || true

echo "== 完成 =="
date '+%H:%M:%S'
