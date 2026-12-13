#!/usr/bin/env bash
# Local helper: run a dotnet command in the SDK container (CI uses setup-dotnet).
# Usage: scripts/dotnet.sh 'dotnet test'
ROOT="$(cd "$(dirname "$0")/.." && pwd)"; C="${SDK_CACHE:-/home/claw/work-tmp/sdk-langs/cache}"
docker run --rm --network host -e DOTNET_NOLOGO=1 -e DOTNET_CLI_TELEMETRY_OPTOUT=1 -e NUGET_PACKAGES=/nuget \
  -e FINATIC_BASE_URL -v "$C/nuget:/nuget" -v "$ROOT:/w" -w /w mcr.microsoft.com/dotnet/sdk:8.0 \
  sh -c "$1; rc=\$?; chown -R $(id -u):$(id -g) /w /nuget; exit \$rc"
