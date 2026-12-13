#!/usr/bin/env bash
# Write the webhook event-type table from the curated spec.
set -euo pipefail
ROOT="$(cd "$(dirname "$0")/.." && pwd)"; cd "$ROOT"
python3 scripts/gen_webhook_event_types.py
python3 scripts/gen_primitive_unions.py
