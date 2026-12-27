#!/usr/bin/env bash
# Makes a map from a seed with tools/mapgen, checks it and exports it; prints its usage when given nothing.
# args: generate|export|choices ...
set -euo pipefail
GUO_NEEDS_GODOT=0 . "$(dirname "$0")/../_shared/common.sh" || exit 1
if [ $# -eq 0 ]; then set -- --help; fi
exec "$UO_PYTHON" "$UO_TOOLS/mapgen/run.py" "$@"
