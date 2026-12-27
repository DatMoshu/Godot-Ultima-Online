#!/usr/bin/env bash
# Makes, resets, starts and reports the private dev world (populated shard, ready accounts, snapshot) and leases its accounts.
# args: make [--force] | reset | status | start | stop | account lease/release/list | run "what" [-- client args]
set -euo pipefail
. "$(dirname "$0")/../_shared/common.sh" || exit 1
exec "$UO_PYTHON" "$UO_TOOLS/dev_world/run.py" "$@"
