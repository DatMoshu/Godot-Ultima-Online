"""The licence texts that every GUO build carries (tools/notices builds the file)."""

from __future__ import annotations

import shutil
from pathlib import Path

NAME = "THIRD-PARTY-NOTICES.txt"


def missing(project: Path) -> str | None:
    """Why a build of this project would lack the licence texts, or None. Every export asks before it starts."""
    source = Path(project) / NAME
    if source.is_file():
        return None
    return f"{source} is missing, and every build must carry the licence texts. Write it with: python tools/notices/run.py"


def add_to_build(project: Path, folder: Path) -> Path:
    """Put the notices beside the exported program. An export without them must not be handed out, so a missing file raises."""
    problem = missing(project)
    if problem:
        raise FileNotFoundError(problem)
    return Path(shutil.copyfile(Path(project) / NAME, Path(folder) / NAME))
