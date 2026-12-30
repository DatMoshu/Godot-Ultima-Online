"""Building GUO's C# from tools, the way the timing tools need it.

The editor, and a client started with ``--path``, run the Debug build in
``.godot/mono/temp/bin/Debug``, which GUO.csproj compiles optimised. Only a
build made with ``GuoStepThrough=true`` (for a debugger) turns the JIT
optimiser off. ClassicUO, which GUO is timed against, is built Release, so the
timing tools still rebuild that folder with ``-p:Optimize=true`` before they
run: a step-through build left there is never timed (ADR-0007's B4 results,
2026-09-28). The next plain ``dotnet build`` or editor build is the project's own.
"""

from __future__ import annotations

import subprocess

from .config import Config


def build_client(cfg: Config, optimize: bool | None = True) -> None:
    """Rebuild GUO's assembly where the client loads it from; optimised unless asked otherwise.

    ``None`` builds as the project says (optimised, unless ``GuoStepThrough``).
    ``--no-incremental``, because MSBuild does not count a changed Optimize
    property as a reason to recompile.
    """
    project = cfg.godot_project / "GUO.csproj"
    props = [] if optimize is None else [f"-p:Optimize={str(optimize).lower()}"]
    print(f"[build] GUO{''.join(f', {p[3:]}' for p in props)}", flush=True)
    subprocess.run(
        ["dotnet", "build", str(project), "--no-incremental", *props, "-v", "q", "--nologo"],
        check=True,
    )
