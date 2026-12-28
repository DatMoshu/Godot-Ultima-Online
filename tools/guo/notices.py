"""The licence texts that every GUO build carries (tools/notices builds the file)."""

from __future__ import annotations

import shutil
from pathlib import Path

NAME = "THIRD-PARTY-NOTICES.txt"


def add_to_build(project: Path, folder: Path) -> Path:
    """Put the notices beside the exported program. An export without them must not be handed out, so a missing file raises."""
    return Path(shutil.copyfile(Path(project) / NAME, Path(folder) / NAME))
