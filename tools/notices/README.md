# tools/notices

Builds `godot/GUO/THIRD-PARTY-NOTICES.txt`, the licence texts that travel with every GUO build.

```
python tools/notices/run.py            write the file again (needs the network)
python tools/notices/run.py --check    is it complete and up to date? no network
```

GUO contains other people's work: ClassicUO, the 3D views from UltimateProtocol, a few libraries, Godot and .NET. Most
of their licences ask for one thing: the copyright notice and the licence text stay with every copy.

- The texts of the smaller parts come from `LICENSE`, `docs/upstream/` and the asset folders. `PARTS` in `run.py`
  lists them.
- Godot's notices come from the release tag that `GODOT_VERSION` in `launchers/_shared/config.bat` names, .NET's from
  the tags in `DOTNET` in `run.py`. Writing the file records their hashes in `engine.sha256`, so a cut or edited text
  shows.
- Every export stops before it starts when the file is missing. `tools/windows`, `tools/steamdeck` and `tools/web` put
  it next to the exported program and inside its package; `tools/android` packs it into the APK as
  `assets/THIRD-PARTY-NOTICES.txt`.

Run it after you change a licence text, add code, art or a library by someone else, or move to another Godot or .NET
version. `test_notices.py`, which CI runs, fails until you do for a changed text, a new Godot version, a new .NET
version in `GUO.csproj`, or a new package, DLL reference or Android add-on library. It can't see code or art you copy
in, so add those to `PARTS` yourself. Nor can it see the libraries a new Godot version puts in the APK, or a newer
.NET patch release from a newer SDK: after a new Godot version, compare `docs/upstream/ANDROID_LIBRARIES.md` with the
APK.
