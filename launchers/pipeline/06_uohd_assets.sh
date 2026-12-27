#!/usr/bin/env bash
# Checks which optional files of the UOHD 3D views are installed and valid.
# args: check, or sample --out DIR
#   06_uohd_assets.sh            what is installed, and is it usable
# The views work without any of these files. The install is only read.
# See docs/uohd_views.md and tools/uohd_assets/README.md.
set -euo pipefail
. "$(dirname "$0")/../_shared/common.sh" || exit 1
exec "$UO_PYTHON" "$UO_TOOLS/uohd_assets/run.py" "$@"
