#!/usr/bin/env bash
# Builds or checks a pack of 3D models for the 3D views, without any UO picture in it.
# args: build --sources FILE --out PACK.zip, choices --review DB --out FILE, or check PACK.zip
# The client paints the models from the player's own UO files. The install is
# only read, for the size and the outline of each piece of art.
# See tools/model_pack/README.md and docs/data_formats.md section 62.
set -euo pipefail
. "$(dirname "$0")/../_shared/common.sh" || exit 1
exec "$UO_PYTHON" "$UO_TOOLS/model_pack/run.py" "$@"
