# tools/side_by_side

ClassicUO and GUO live on one monitor, side by side, standing on one tile, so
a difference can be walked around. ClassicUO takes the left half on the owner
account, GUO the right on the first of `UO_SHARD_GM_ACCOUNTS`; both `[go` to
the same spot and the shard is pinned to daylight. `--character NAME` is who
the placing run and ClassicUO both log in as. `--map N` requires that facet.
With `--cuo-only --dump LABEL`, the placing run captures GUO in Classic
water mode and disconnects. ClassicUO then logs in on the same character
and uses its injected capture hook to hide gumps and request its dump. The two clients report their
local player, facet, exact x/y/z, viewport and zoom in their dumps.
`--accept LABEL` verifies both dumps against placement and records the
capture token, source revision, binary and dump hashes, observations,
coverage and mismatch counts in `identity.json`. Reusing a label starts a
new attempt and clears the previous reference. Renderer mismatches remain
in `diff.md` and give a nonzero exit. ClassicUO is built and driven by `tools/ab_compare`,
whose code this reuses. Needs a shard and the desktop for the half minute
ClassicUO takes to log in.

## Run

```
launchers\dev\side_by_side.bat --monitor NAME --place britain-street
launchers\dev\side_by_side.bat --at 1602 1591
launchers\dev\side_by_side.bat --cuo-only --dump water_docks --at 1499 1761 -3 --map 0 --character NAME
launchers\dev\side_by_side.bat --accept water_docks
launchers\dev\side_by_side.bat --list-monitors
```

## Tests

`python -m pytest tools/side_by_side/test_side_by_side.py` exercises placement
and reference validation without connecting to a shard.
