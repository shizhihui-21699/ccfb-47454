#!/usr/bin/env bash
# 运行全部单元/集成测试（xUnit，零外部依赖、全离线）。
set -euo pipefail
cd "$(dirname "$0")/.."
dotnet test tests/SARDrift.Core.Tests/SARDrift.Core.Tests.csproj -c Release
