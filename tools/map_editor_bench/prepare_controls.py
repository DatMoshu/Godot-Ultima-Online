"""Prepare a temporary headless editor test build. See README.md for the run and restore commands."""
import json
import sys
from pathlib import Path
from xml.sax.saxutils import escape

HERE = Path(__file__).resolve().parent
sys.path.insert(0, str(HERE.parent))

from guo.config import load_config
from judge.cells import MapHeights, course_cells


def prepare(out: Path):
    config = load_config()
    source = config.root / "godot/GUO/addons/guo_editor/EditorSmokeWorldSpeed.cs"
    source_text = source.read_text(encoding="utf-8")
    call = "AddWorldSpeedSteps(Headless ? 3 : 20);"
    if source_text.count(call) != 1:
        raise RuntimeError("the speed smoke entry point changed")
    course = json.loads((HERE / "course-deck-2.json").read_bytes())
    heights = MapHeights(config.client_data, course["facet"])
    try:
        cells = course_cells(heights, heights.size, course, 1)
    finally:
        heights.close()
    out.mkdir(parents=True, exist_ok=False)
    path = out / "cells.json"
    path.write_text(json.dumps(cells), encoding="utf-8")
    steps = (HERE / "controls.inc").read_text(encoding="utf-8").replace("CELLS_FILE", json.dumps(str(path)))
    (out / "Controls.cs").write_text(source_text.replace(call, steps), encoding="utf-8")
    target = out / "Controls.targets"
    target.write_text(f"""<Project>
  <ItemGroup Condition="'$(MSBuildProjectName)'=='GUO'">
    <Compile Remove="addons/guo_editor/EditorSmokeWorldSpeed.cs" />
    <Compile Include="{escape(str(out / 'Controls.cs'))}" />
  </ItemGroup>
</Project>
""", encoding="utf-8")
    print(target)


if __name__ == "__main__":
    prepare(Path(sys.argv[1]).resolve())
