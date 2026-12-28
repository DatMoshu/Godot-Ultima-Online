"""Every build carries the licence texts, and the file with them is complete. No engine, no network."""

import importlib.util
import re
import sys
from pathlib import Path

import pytest

ROOT = Path(__file__).resolve().parents[2]
sys.path.insert(0, str(ROOT / "tools"))
from guo import notices as shared  # noqa: E402

spec = importlib.util.spec_from_file_location("notices_run", Path(__file__).with_name("run.py"))
tool = importlib.util.module_from_spec(spec)
spec.loader.exec_module(tool)


def text() -> str:
    return tool.read(tool.OUT) + "\n"


def test_the_file_is_complete():
    assert tool.problems(text()) == []


def test_a_changed_or_missing_text_is_noticed():
    assert tool.problems(text().replace("Alex Yankov", "somebody")) != []
    assert tool.problems(text().replace("SharpGLTF", "another library")) != []
    assert tool.problems(text().replace(tool.godot_version(), "4.0-stable")) != []


def test_a_cut_or_edited_engine_text_is_noticed():
    godot, dotnet, *_ = tool.engine_headings()
    full = text()
    cut = full[:full.index(godot)] + godot + "\nCopyright (c) 2014-present Godot Engine contributors\n\n" + full[full.index(dotnet):]
    assert any("Godot Engine" in problem for problem in tool.problems(cut))
    edited = full[:full.index(dotnet)] + full[full.index(dotnet):].replace("Copyright (c) .NET Foundation", "Copyright (c) somebody")
    assert any(".NET" in problem for problem in tool.problems(edited))


def test_every_framework_the_client_targets_has_its_notices(monkeypatch):
    monkeypatch.setattr(tool, "DOTNET", {"8.0.34": tool.DOTNET["8.0.34"]})
    assert any("targets .NET 9.0" in problem for problem in tool.problems(text()))


def test_an_android_library_without_a_licence_is_noticed():
    problems = tool.problems(text().replace("androidx.window", "another library"))
    assert any("Android library androidx.window" in problem for problem in problems)


def copy_of_what_the_check_reads(tmp_path: Path) -> Path:
    for part in ("launchers/_shared/config.bat", *tool.PROJECTS):
        (tmp_path / part).parent.mkdir(parents=True, exist_ok=True)
        (tmp_path / part).write_bytes((ROOT / part).read_bytes())
    return tmp_path


@pytest.mark.parametrize("path, library", [("godot/GUO/GUO.csproj", "Microsoft.Data.Sqlite"),
                                           ("tools/plugin_host/GUO.PluginHost.csproj", "System.Data.SQLite")])
def test_a_new_library_is_noticed(tmp_path, monkeypatch, path, library):
    project = copy_of_what_the_check_reads(tmp_path) / path
    project.write_text(project.read_text(encoding="utf-8").replace(
        "</Project>", f'<ItemGroup><PackageReference Include="{library}" Version="1.0.0" /></ItemGroup></Project>'),
        encoding="utf-8")
    full = text()
    monkeypatch.setattr(tool, "ROOT", tmp_path)
    assert any(library in problem for problem in tool.problems(full))


def test_a_new_godot_version_is_noticed(tmp_path, monkeypatch):
    copy_of_what_the_check_reads(tmp_path)
    old = text()
    config = tmp_path / "launchers" / "_shared" / "config.bat"
    config.write_text(config.read_text(encoding="utf-8").replace(f"GODOT_VERSION={tool.godot_version()}", "GODOT_VERSION=4.99-stable"),
                      encoding="utf-8")
    monkeypatch.setattr(tool, "ROOT", tmp_path)
    assert any("Godot Engine 4.99-stable" in problem for problem in tool.problems(old))


@pytest.mark.parametrize("platform", ["windows", "steamdeck", "android", "web"])
def test_every_export_packs_it(platform):
    preset = (ROOT / "tools" / platform / "export_presets.template.cfg").read_text(encoding="utf-8")
    included = re.search(r'^include_filter="([^"]*)"', preset, re.M)[1]
    assert shared.NAME in [part.strip() for part in included.split(",")]


def test_it_lands_beside_the_program(tmp_path):
    assert shared.add_to_build(ROOT / "godot" / "GUO", tmp_path).read_bytes() == tool.OUT.read_bytes()


def test_an_export_without_it_stops(tmp_path):
    with pytest.raises(OSError):
        shared.add_to_build(tmp_path / "no project", tmp_path)


def test_no_path_of_this_computer_is_in_it():
    assert not re.search(r"[A-Za-z]:[\\/]Users|/home/|/Users/", text())
