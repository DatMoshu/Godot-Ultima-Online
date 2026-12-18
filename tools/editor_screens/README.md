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

`screens.json` holds the authored notes. Its `shared` array defines a
`purpose` and an `origin` (`guo` or `godot`) for each exact `class` and
`text` match. Include `tooltip` for blank text or when the tooltip
distinguishes controls with the same class and text. A class/text pair
can have one rule without a tooltip or several rules with distinct
tooltips. If those fields still identify controls with different meanings,
assign their purposes using the per-screen keys.

Each screen ID maps to `reach` (an ordered path written with arrows),
`purpose` (stable keys mapped to screen-specific descriptions),
`known_problems` and `states_shown`. A screen-specific purpose wins over
a shared purpose. Copy the `key` from the screen's merged JSON or control
row. Each problem uses `<control key> — <visible observation>` and must
reference a control in that screen. Record only states visible in the capture.

The merge reports missing reach and counts missing purposes for interactive
controls separately from the other measured controls. The Godot toolbar is
visible in the PNGs, but the capture currently measures GUO regions only.
The measured PNGs and JSON stay in place when you merge. See
[the data format](../../docs/data_formats.md#60-editor-screen-review-guoeditor-screen1).

Run `python -m pytest -q tools/editor_screens` for the synthetic fixture
tests. They need no game install or running editor.
