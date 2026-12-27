#!/usr/bin/env bash
# Builds town buildings from specs with your UO client's tiles (tools/buildings); prints its usage when given nothing.
# args: list|build|sheet|put|parts ...
set -euo pipefail
GUO_NEEDS_GODOT=0 . "$(dirname "$0")/../_shared/common.sh" || exit 1
if [ $# -eq 0 ]; then set -- --help; fi
exec "$UO_PYTHON" "$UO_TOOLS/buildings/run.py" "$@"
