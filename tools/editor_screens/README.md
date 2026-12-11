# GUO editor screen review

Run from a checkout with the pinned Godot .NET editor, .NET SDK, Python and
the configured UO client install. The capture opens the windowed editor,
visits the GUO screens and exits. Allow several minutes.

- On Windows, run `launchers\dev\editor_screens.bat --out D:/runs/guo-review`.
- On Linux or macOS, run `launchers/dev/editor_screens.sh --out /tmp/guo-review`.
- Reuse the Debug build by adding `--no-build`.
- Rebuild the page and merged JSON from an existing capture with
  `python tools/editor_screens/run.py --merge-only <dir>`.

Use an empty external directory for each capture. If you omit `--out`, the
runner uses a timestamped directory under `Config.build/editor_screens`.
Set `UO_BUILD_DIR` to an external folder if the build directory currently
resolves inside the checkout. See `editor.log` in the capture folder if the
editor fails.

Open `index.html` directly in a browser. Pick a screen from the groups on
the left, hover or focus a control row to locate it in the image, and click
the image for the full-size PNG. Keep the page with its capture files.
The output contains private client art and belongs outside source control.

`screens.json` holds the authored notes. Each screen ID maps to `reach` (steps
as a string or null), `purpose` (stable control keys mapped to strings),
`known_problems` and `states_shown` (arrays of strings). Inspect the `key`
field in the screen's merged JSON or in a control row. A key includes the
region and relative node segments, for example `assets/HBoxContainer[0]/Search`.
The measured PNGs and JSON stay in place when you merge. See
[the data format](../../docs/data_formats.md#60-editor-screen-review-guoeditor-screen1).

Run `python -m pytest -q tools/editor_screens` for the synthetic fixture
tests. They need no game install or running editor.
