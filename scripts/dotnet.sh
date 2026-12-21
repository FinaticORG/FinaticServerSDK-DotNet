#!/usr/bin/env bash
# Local helper: run a dotnet command in the SDK container (CI uses setup-dotnet).
# Usage: scripts/dotnet.sh 'dotnet test'
# SDK_CACHE overrides the NuGet cache location (default: <repo>/build/cache, git-ignored).
set -euo pipefail
ROOT="$(cd "$(dirname "$0")/.." && pwd)"
C="${SDK_CACHE:-$ROOT/build/cache}"
mkdir -p "$C/nuget"
CMD="${1:?usage: scripts/dotnet.sh '<command>'}"
# The command is passed as a positional argument to sh ($1 inside the container), never spliced into the script text.
docker run --rm --network host -e DOTNET_NOLOGO=1 -e DOTNET_CLI_TELEMETRY_OPTOUT=1 -e NUGET_PACKAGES=/nuget \
  -e FINATIC_BASE_URL -v "$C/nuget:/nuget" -v "$ROOT:/w" -w /w mcr.microsoft.com/dotnet/sdk:8.0 \
  sh -c '/bin/sh -c "$1"; rc=$?; chown -R "$2:$3" /w /nuget; exit $rc' sh "$CMD" "$(id -u)" "$(id -g)"
