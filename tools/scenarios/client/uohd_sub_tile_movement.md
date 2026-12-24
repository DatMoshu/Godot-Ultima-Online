# UOHD sub-tile movement

Use a disposable character on a UOHD shard with server-side sub-tile movement
enabled. New profiles follow the shard by default. Turn off **Use sub-tile
walking when allowed** under **Options → UOHD**, apply and walk across a clear
tile to verify full-tile movement. Re-enable and apply without reconnecting.
Right-click to walk in 16 directions with a 6/22 tile stride. Hold Alt while
walking with the mouse for a 2/22 tile stride. On clear ground, turn and reverse, and
check that position stays continuous across tile boundaries. Use a blocked
edge to check that a rejected step leaves the player at the server's position.
Walk away from the obstacle, reconnect with the same character and walk again.
Use pathfinding to reach a visible tile. The eight-direction art and existing
animations should still play normally.

Restart the UOHD shard with server-side sub-tile movement disabled. Keep the
client preference enabled, connect again, and verify that the readout changes
to **Current shard: UOHD, whole tiles only** and the character walks
one full tile per step while the connection still uses UOHD framing.

With the same profile option enabled on a stock shard, verify that login
and whole-tile walking still work. The headless
`DiagnosticsFunctionalProbe.tscn` checks the policy/preference combinations,
the shard readout, transmitted step sizes, signed sub-position wrap and stock
packet lengths. The protocol contract is in [data formats, section 46](../../../docs/data_formats.md#uohd-movement-negotiation).

## Shared collision and framing (UltimateProtocol)

GUO's UOHD movement uses the same shared modules as ClassicUO and the servers,
copied into `godot/GUO/src/Game/{Movement,WorldModels/Shared,Shapes}` and
`src/Network/ClassicWire*.cs` by `task shared:sync` (never edited in this
repository). On a UOHD shard, check:

- **Footprints.** Walk with short steps beside a table, a chair and a wall
  corner. The client stops at the same place the server does: a step whose
  body disc would overlap a footprint is not sent, so no rejection follows.
  With a `models.bin` (`UOHD_WORLD_MODELS_DIRECTORY`, or `world_models/` in
  the UO data folder), 3D collision volumes are used; without one the log
  stays quiet and the embedded Shapes footprints are used.
- **Exact crossings.** A short step across a tile edge lands on the tile it
  crosses into; it never slides diagonally around a blocked corner.
- **Remote movement.** With the observer's walking preference off, watch a
  second player and an NPC take short steps within one tile and cross an edge.
  On a sailing ship, watch the second player walk on deck as the hull moves.
  A matching equipment update must leave the stride in progress. The headless
  diagnostics probe dispatches extended `0x77` and `0x78` packets for these cases.
- **Swimming.** Walk into deep water from a beach: unmounted human steps in
  water take the swimming pace (slower than walking/running on land) and
  stepping out restores the normal pace.
- **Spell fields.** Outside Felucca, walk through a fire or poison field: the
  exact field graphics are passable as on the server. In Felucca they block.
- **Items.** A dropped item reported with a sub-position (31-byte `0xF3`)
  keeps it; the item reads the tile centre once it is picked up.

On a stock shard, the same profile loads none of the UOHD collision data,
spell fields stay passable everywhere, and a client before 7.0.9 reads the
24-byte `0xF3`. `tools/network_tests` checks the packet lengths, the
24/26/31-byte `0xF3`, the walk request and the array-backed frames, and the
headless `DiagnosticsFunctionalProbe.tscn` checks the live framing switch.
