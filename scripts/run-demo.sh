#!/usr/bin/env bash
# 一键构建并运行海上搜救漂移推算助手端到端演示（全离线）。
set -euo pipefail
cd "$(dirname "$0")/.."

echo "[1/3] 还原并构建解决方案（Release）..."
dotnet build SARDrift.sln -c Release

echo "[2/3] 运行 4 轮口述端到端演示..."
dotnet run --project src/SARDrift.Cli -c Release --no-build -- demo --output-dir output

echo "[3/3] 产物："
ls -lh output/
echo
echo "完成。报告：output/漂移推算报告.md；地理数据：output/search-case.geojson；工具轨迹：output/agent-trace.json"
