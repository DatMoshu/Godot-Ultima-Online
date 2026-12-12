# UOHD walking

Build GUO with the pinned .NET engine and run the diagnostics smoke from the
repository root with the engine console on PATH.

```
godot-console --headless --path godot/GUO res://addons/guo_editor/Tests/DiagnosticsFunctionalProbe.tscn
```

Require a diagnostics functional PASS and exit code zero. Then use a scratch
profile and a clear walking lane on stock and UOHD test shards. Record both
revisions, platform, policy, step size and acknowledgement for each case.

1. Leave GUO_UOHD_ENDPOINT unset. Enter stock with a fresh profile. Confirm
   the option defaults off, walk a tile, and verify a seven-byte request.
2. Enter an announcing v1 shard. Check the policy in both Options views.
   Change the preference and re-enter for each row in the
   [movement table](../../../docs/data_formats.md#uohd-movement-negotiation).
   Verify nine-byte requests throughout and signed offsets in both directions.
   Pathfinding should always take whole steps.
3. Deny a queued step, verify rollback to the shard position and resume.
   Generate a mismatched acknowledgement on the test shard. Verify resync,
   then three consecutive acknowledged steps with matching coordinates.
4. Reconnect to stock with the preference saved on. Verify standard framing
   and whole steps again. Repeat with a legacy v1 shard using only its exact
   configured endpoint and verify that a different stock endpoint stays stock.
