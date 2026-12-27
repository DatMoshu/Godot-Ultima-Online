"""The buildings of the towns, from tools/buildings. They do not depend on the map, so helper programs make them while the land
and the roads are drawn: `python pieces.py NAME...` makes those buildings and writes them to stdout, one pickle each.
"""
import os
import pickle
import subprocess
import sys
import threading
from pathlib import Path

HELPERS = 2


class Pieces:
    """Buildings by (name, facing), each made once; None for one that did not pass its checks. The helpers make every facing
    of `names`, in that order."""

    def __init__(self, names=()):
        self._made, self._maker, self._helpers = {}, None, []
        for k in range(HELPERS if names else 0):
            helper = subprocess.Popen([sys.executable, __file__, *names[k::HELPERS]], stdout=subprocess.PIPE, env={**os.environ, "OPENBLAS_NUM_THREADS": "1"})
            self._helpers.append(helper)
            threading.Thread(target=self._collect, args=(helper.stdout,), daemon=True).start()

    def _collect(self, pipe):
        try:
            while True:
                key, piece = pickle.load(pipe)
                self._made[key] = piece
        except (EOFError, OSError, ValueError, pickle.UnpicklingError):     # the helper is done, or was stopped
            pass

    def __call__(self, name, facing):
        """The building; one that no helper has finished yet is made here."""
        if (name, facing) not in self._made:
            self._maker = self._maker or _maker()
            self._made[name, facing] = self._maker(name, facing)
        return self._made[name, facing]

    def close(self):
        """Stop the helpers: no more buildings are needed."""
        for helper in self._helpers:
            helper.kill()
            helper.wait()


def _maker():
    folder = str(Path(__file__).resolve().parents[2] / "buildings")
    if folder not in sys.path:
        sys.path.insert(0, folder)
    from buildgen import build, output, spec
    from buildgen.kit import Kit
    kit = Kit()

    def make(name, facing):
        made = build.build({**spec.load(spec.find(name)), "facing": facing}, kit)
        return output.piece(made) if made["pass"] else None
    return make


def _help(names):
    make = _maker()
    for name in names:
        for facing in "SNEW":
            made = pickle.dumps(((name, facing), make(name, facing)))
            try:
                sys.stdout.buffer.write(made)
                sys.stdout.buffer.flush()
            except OSError:     # nobody listens any more
                os._exit(0)


if __name__ == "__main__":
    _help(sys.argv[1:])
