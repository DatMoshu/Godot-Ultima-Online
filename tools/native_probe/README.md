# native_probe: the native world-entry gate

One command, one exit code: does a real client get a player into the world on the dev shard, with the window
caption the player sees at login and at world entry?

```
launchers\dev\native_probe.bat --account <lane> [--target source|release] [--exe <GUO.exe>]
python tools/native_probe/run.py --self-check     verdict rules on canned logs (no client, no shard)
python -m pytest tools/native_probe               the same rules as unit tests
```

## What passes

The run starts the client with `--account <lane> --ui-probe --scratch-profile --no-focus --window-size 1280,720`
and a scratch profile per run. It passes only when all of these hold in the client's own log:

| Check | Evidence in the log |
|---|---|
| The client exits 0 | the runner's exit code (a timeout fails) |
| The probe finished OK | `[GUO] ui probe: ok` (the world, the rendered viewport and the backpack were checked in game) |
| Caption at login | `[GUO] window title: Godot Ultima Online stage=login` |
| Caption at world entry | `[GUO] window title: Godot Ultima Online stage=world` |

The caption lines come from `GameController.LogWindowTitle`, which reads the window's text back from the OS
(`GetWindowTextW` on the game window's handle), not the string the client meant to set. The login line is written
when the login scene loads; the world line when the game scene loads at world entry. `--expect <caption>` changes
the expected caption (default `Godot Ultima Online`).

Live caption sampling (a 0.15 s poll of window captions, as the older batch probe did) still runs beside the client
and is printed as `info`. It is not the gate: a quick world entry can finish between two samples, which is exactly
why the gate moved to the client's own lines.

## Targets

- `--target source` (default): `launchers\game\play.bat` in this checkout, the ordinary player path.
- `--target release --exe <path>`: a packaged `GUO.exe`, for example from `tools/windows/run.py export --release`.

## Accounts and safety

- `--account` must be one of `UO_SHARD_GM_ACCOUNTS` in the configuration; its password comes from the configuration
  and goes to the client in its environment. Nothing is printed.
- Take an Org lease on the lane account first and release it after, so no other seat logs the same account in
  (one login kicks the other):
  `python D:/.projects/.Org/tools/org/run.py lease take guo-shard-account-<name> --holder <seat> --minutes 30`
- Do not open bare TCP connections to the shard (port 2593); the shard denylists the address for 15 minutes.
- The run never touches the owner's clients or profiles: the client uses a scratch profile under the run folder.

## Output

Each run writes to `<build>/native_probe/<UTC stamp>-<target>/` (or `--out`):

- `native-native.log`: the client's log (the evidence the verdict reads);
- `native.png` when the client took its frame (`--screenshot-name native`);
- `verdict.txt`: one line per check and `native probe PASSED|FAILED`;
- `native-native.exit`: `0` or `1`.

The run folder is the evidence; delete scratch under it when the story ends
(`<run>/scratch` holds the per-run profile and caches).

## Exit codes

| Code | Meaning |
|---|---|
| 0 | every check passed |
| 1 | a check failed (see `verdict.txt`) or the client timed out |
| 2 | the account is not a configured GM lane account, or no GM password is configured |

## Pointing the batch recipe here

The batch recipe's native step should run this tool instead of its own sampler and `stage` inference. Its pass rule
becomes `exit 0 and ui probe ok and the captions at login and world`, and the batch receipt reads the `verdict.txt`
lines instead of the sampled `observed captions` line.
