#!/usr/bin/env bash
# Measures how fast the editor's World tab is on a fixed course (frame times, input and edit latency, jumps), one arm, pace and zoom per run; shows the editor window on top for a few minutes.
# args: --arm shipped|optimised --pace shipped|open --zoom 1.0|0.5|0.4 --out FOLDER
set -euo pipefail
. "$(dirname "$0")/../_shared/common.sh" || exit 1
exec "$UO_PYTHON" "$UO_TOOLS/map_editor_bench/run.py" "$@"
