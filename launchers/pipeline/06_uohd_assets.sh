#!/usr/bin/env bash
# Checks which optional files of the UOHD 3D views are installed and valid, or builds straight walls for them from your own UO art.
# args: check, or build [--out DIR], or sample --out DIR
#   06_uohd_assets.sh            what is installed, and is it usable
#   06_uohd_assets.sh build      world models: walls, windows and doors
# The views work without any of these files. The install is only read. What build makes is your own
# UO data, in your workspace: never commit or share it. See docs/uohd_views.md and tools/uohd_assets/README.md.
set -euo pipefail
. "$(dirname "$0")/../_shared/common.sh" || exit 1
exec "$UO_PYTHON" "$UO_TOOLS/uohd_assets/run.py" "$@"
