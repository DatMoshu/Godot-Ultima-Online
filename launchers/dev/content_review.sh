#!/usr/bin/env bash
# Captures GUO-only gumps and world content in one client session, checks each picture and prints pass, fail or blocked per case.
# args: check, list, case ID --account NAME, batch --account NAME, approve ID --verdict V --by NAME --note TEXT, gallery --out DIR
set -euo pipefail
. "$(dirname "$0")/../_shared/common.sh" || exit 1
exec "$UO_PYTHON" "$UO_TOOLS/content_review/run.py" "$@"
