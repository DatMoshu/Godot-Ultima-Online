## What this changes

<!-- One subsystem or one fix. What and why. -->

## Kind of change

- [ ] Ported upstream files (tier: verbatim / shim / rewrite)
- [ ] Renderer, input or audio (rewrite tier)
- [ ] Parity fix — behaves more like ClassicUO
- [ ] Bug fix
- [ ] Tooling, launchers or CI
- [ ] Docs

## Evidence

<!-- "Ported" is not "working". Say which of these you actually have. -->

| Command / scenario | Result, warnings or reason not run |
|---|---|
| | |

- [ ] `dotnet build godot\GUO\GUO.csproj` passes
- [ ] `launchers\dev\smoke.bat` passes against a real install
- [ ] Screenshot / parity diff attached (for anything visible)
- [ ] Played it on a shard (which one?)
- [ ] Depth World or batcher change (`src/Render/DepthWorld`, `UltimaBatcher2D*`, ordered-world shaders): a Labs
      Debug build (`-p:GuoLabs=true`) passes `godot-console --path godot/GUO -- --batcher-probe` on a real GPU
      (CI does not run it; `smoke.bat` runs it only with `GuoLabs=true`)

## Checklist

- [ ] Nothing under `sources/` edited
- [ ] Ported files kept faithful; unavoidable changes marked `PORT DEVIATION (GUO)`
- [ ] `docs/port_status.md` regenerated if porting progress changed
- [ ] No game data, captures from game data, or personal paths committed
- [ ] `python tools/privacy_scan/run.py --staged` passes
- [ ] Logs/screenshots reviewed for credentials, account names, private addresses and device IDs
- [ ] New media has licence/creator/provenance; pixel art remains unfiltered

## Risks and remaining verification

<!-- Include platform limits, profile/data compatibility and checks still needed.
     Link relevant ADRs or issues. Write "none known" only when justified. -->
