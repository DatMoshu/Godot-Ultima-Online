"""Keep the optional Fit Lab browser out of Godot's startup extension list."""

import argparse
from pathlib import Path
from tempfile import NamedTemporaryFile


CEF_EXTENSION = b"res://addons/godot_cef/godot_cef.gdextension"


def isolate_browser(project: Path) -> None:
    addon = project / "addons" / "godot_cef"
    if not addon.is_dir():
        return

    # The editor dock loads this extension explicitly. Keep the editor's
    # resource scan from registering it for game and headless startup.
    ignored = addon / ".gdignore"
    if not ignored.exists():
        ignored.touch(exist_ok=True)

    extensions = project / ".godot" / "extension_list.cfg"
    try:
        original = extensions.read_bytes()
    except FileNotFoundError:
        return
    kept = b"".join(
        line for line in original.splitlines(keepends=True)
        if line.strip() != CEF_EXTENSION
    )
    if kept == original:
        return

    with NamedTemporaryFile(dir=extensions.parent, delete=False) as stream:
        temporary = Path(stream.name)
        stream.write(kept)
    try:
        temporary.replace(extensions)
    finally:
        temporary.unlink(missing_ok=True)


if __name__ == "__main__":
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("project", type=Path)
    try:
        isolate_browser(parser.parse_args().project)
    except OSError as error:
        parser.exit(1, f"[CEF] Could not prepare the editor browser: {error}\n")
