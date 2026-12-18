#!/usr/bin/env bash
# Captures the GUO editor in a window and writes an offline review page.
# args: --out <dir> | --merge-only <dir> | --no-build
set -euo pipefail
. "$(dirname "$0")/../_shared/common.sh" || exit 1
exec "$UO_PYTHON" "$UO_TOOLS/editor_screens/run.py" "$@"
