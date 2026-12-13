#!/usr/bin/env bash
# Print the SDK version (source of truth: src/Finatic.Server/Finatic.Server.csproj).
set -euo pipefail
ROOT="$(cd "$(dirname "$0")/.." && pwd)"
sed -n 's#^ *<Version>\(.*\)</Version>$#\1#p' "$ROOT/src/Finatic.Server/Finatic.Server.csproj"
