# tools/notices

Builds `godot/GUO/THIRD-PARTY-NOTICES.txt`, the licence texts that travel with every GUO build.

```
python tools/notices/run.py            write the file again (needs the network once)
python tools/notices/run.py --check    is it complete and up to date? no network
```

GUO contains other people's work: ClassicUO, the 3D views from UltimateProtocol, a few libraries, Godot and .NET. Most
of their licences ask for one thing: the copyright notice and the licence text stay with every copy.

- The texts of the smaller parts come from `docs/upstream/` and the asset folders. `PARTS` in `run.py` lists them.
- Godot's and .NET's own notices come from the release tags named in `run.py` and `launchers/_shared/config.bat`.
- `tools/windows`, `tools/steamdeck` and `tools/web` put the file next to the exported program. `tools/android` packs it into
  the APK as `assets/THIRD-PARTY-NOTICES.txt`. An export without it fails.

Run it after you change a licence text, add a package or an asset by someone else, or move to another Godot or .NET
version. `test_notices.py` fails until you do; CI runs it with the other Python tests.
