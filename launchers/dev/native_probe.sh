#!/usr/bin/env bash
# Native world-entry gate: starts the client (source play.bat or a packaged GUO.exe) on the dev shard and passes only when it logs ui probe ok and the window caption at login and at world entry; exit 0 only on pass.
# args: --account LANE [--target source|release] [--exe GUO.exe] [--expect CAPTION] [--timeout SECONDS] [--out DIR] | --self-check
set -euo pipefail
GUO_NEEDS_GODOT=0 . "$(dirname "$0")/../_shared/common.sh" || exit 1
exec "$UO_PYTHON" "$UO_TOOLS/native_probe/run.py" "$@"
