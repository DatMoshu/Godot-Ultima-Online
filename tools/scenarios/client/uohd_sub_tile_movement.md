# UOHD sub-tile movement

Use a disposable character on a UOHD shard with server-side sub-tile movement
enabled. With the client option off, sign in and
walk across a clear tile to verify ordinary full-tile movement. Enable
**Sub-tile movement on UOHD shards (next login)** under UOHD, apply, then sign
out and back in. On clear ground, move along one axis, turn and reverse, and
check that position stays continuous across tile boundaries. Use a blocked
edge to check that a rejected step leaves the player at the server's position.
Use pathfinding to reach a visible tile. The eight-direction art and existing
animations should still play normally.

Restart the UOHD shard with server-side sub-tile movement disabled. Keep the
client preference enabled, connect again, and verify that the character walks
one full tile per step while the connection still uses UOHD framing.

With the same profile option enabled on a stock shard, verify that login
and whole-tile walking still work. The headless
`DiagnosticsFunctionalProbe.tscn` checks transmitted step sizes, signed
sub-position wrap, and fallback to standard packet lengths.
