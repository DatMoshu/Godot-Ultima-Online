# ADR-0060 - Opt-in walking on UOHD shards

Proposed for maintainer review. Layer 1 client option.

## Context

A shard determines the packet lengths it expects. A character's preference
determines how far a direct step should travel within the shard's rules.
Using one switch for both would break framing when a player disables half-steps.

## Proposed decision

Keep movement in GUO. Select UOHD v1 framing per connection from an explicit
endpoint match or a supported shard announcement before character selection.
Keep standard framing otherwise. Clear connection state on reconnect.

Default the character preference to off. Allow half-steps only on UOHD when
the character opts in and the shard permits them. Preserve legacy v1 support
when policy is absent. Keep pathfinding on whole tiles. Treat HD assets and
3D rendering as separate choices.

## Consequences

An explicitly configured legacy endpoint must match the shard. Unknown
announced versions close the connection. Test reconnects, denials and position
correction as well as ordinary walking before release.

See [wire behavior](../data_formats.md#uohd-movement-negotiation) and the
[walking scenario](../../tools/scenarios/client/uohd_walking.md).
