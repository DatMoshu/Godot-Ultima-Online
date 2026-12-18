#!/usr/bin/env bash
# Lists in-game feedback reports and turns new ones into visual-review pages.
# args: list [--dir DIR] [--new] | triage [--dir DIR] [--review-tool RUN_PY] [--out-root DIR]
set -euo pipefail
. "$(dirname "$0")/../_shared/common.sh" || exit 1
exec "$UO_PYTHON" "$UO_TOOLS/feedback_reports/run.py" "$@"
