# dev_world

A ready dev world: a private ModernUO instance with a generated world, accounts
with finished characters, and a snapshot to reset to. Run it through
`launchers/shard/dev_world` (`.bat` / `.sh`).

```
launchers\shard\dev_world.bat make               build the world once and snapshot it
launchers\shard\dev_world.bat start              run it on 127.0.0.1:2600
launchers\shard\dev_world.bat reset              back up what is there, restore the snapshot
launchers\shard\dev_world.bat status             server, snapshot, accounts, leases
launchers\shard\dev_world.bat run "what for"     lease an agent account and play, hidden
launchers\shard\dev_world.bat account lease      take a free account (prints its name)
launchers\shard\dev_world.bat account release agent01
launchers\shard\dev_world.bat stop
```

## Before `make`

The server must be built from this checkout's patches, which add the account
seeder (0028) and the starting kit (0029):

```
launchers\shard\fetch.bat
launchers\shard\build.bat
```

`make` copies that build, without its saves, logs and backups. `--from DIR`
takes another built `Distribution`.

## Accounts

The owner (`UO_SHARD_OWNER`, with the password the shared dev shard uses),
`agent01`..`agent08`, `gm01`..`gm04` and `player01`..`player04`. Each has one
character standing by the West Britain bank with gold, bandages, a dagger, a
candle, food and boots; staff also have a full spellbook. Agent accounts are
game masters unless `UO_DEVWORLD_AGENT_ROLE=lane`. Counts and name prefixes are
the `UO_DEVWORLD_*` settings in `launchers/_shared/config.bat`.

Passwords are generated once into `accounts.json` in the dev world folder and
handed to the client in its environment. They are never printed, logged or put
on a command line.

## Where it lives

`UO_DEVWORLD_DIR`, default `<workspace>\dev_world`, outside the checkout:
`shard\` (the server), `snapshot\`, `backups\` (the last three worlds a reset or
a remake replaced), `accounts.json`, `seed.json`, `leases\`, `server.log`.

A lease is one file per account, created exclusively, so two callers never get
the same one. It expires after eight hours. `run` releases its own when the
client ends.

It listens on loopback only and never touches the shared dev shard. To put it on
another port, set `UO_DEVWORLD_PORT`.

## Tests

`python -m pytest tools/dev_world` (accounts, leases, snapshot and restore; no
server).
