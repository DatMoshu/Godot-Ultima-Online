"""Tests for judge/cells.py: no install, no editor. python test_cells.py"""

from __future__ import annotations

import hashlib
import sys
import unittest
from pathlib import Path

sys.path.insert(0, str(Path(__file__).resolve().parent / "judge"))
import cells  # noqa: E402

SIZE = (7168, 4096)


def flat(x, y):
    return 0


def grass(x, y):
    return 3


class ViewCells(unittest.TestCase):
    def test_flat_ground_is_the_diamond_the_view_cuts_out(self):
        got = cells.view_cells(flat, SIZE, (1000, 1000), 1.0)
        for x, y in got:
            dx, dy = x - 1000, y - 1000
            self.assertLessEqual(abs(22 * (dx - dy)), 608)
            self.assertLessEqual(abs(22 * (dx + dy)), 312)
        self.assertEqual(got, sorted(got))
        self.assertEqual(len(got), len({c for c in got}))
        brute = [(x, y) for x in range(950, 1051) for y in range(950, 1051)
                 if abs(22 * ((x - 1000) - (y - 1000))) <= 608 and abs(22 * ((x - 1000) + (y - 1000))) <= 312]
        self.assertEqual(got, brute)

    def test_a_point_on_an_edge_counts(self):
        # 22 * (dx - dy) = 44 and 22 * (dx + dy) = 44: a view of 88 by 88 holds both on its edges.
        got = cells.view_cells(flat, SIZE, (100, 100), 1.0, (88, 88))
        self.assertIn((102, 100), got)
        self.assertIn((100, 98), got)
        self.assertNotIn((103, 100), got)

    def test_height_lifts_a_cell_and_the_target_stays_at_height_zero(self):
        # The hill is under the target: the view does not follow it.
        def hill(x, y):
            return 100 if (x, y) == (1000, 1000) else 0

        flat_cells = cells.view_cells(flat, SIZE, (1000, 1000), 1.0)
        hill_cells = cells.view_cells(hill, SIZE, (1000, 1000), 1.0)
        self.assertEqual(set(flat_cells) - set(hill_cells), {(1000, 1000)})  # 400 pixels up, off the view
        self.assertEqual(set(hill_cells) - set(flat_cells), set())

    def test_zoom_is_a_scale(self):
        near = cells.view_cells(flat, SIZE, (1000, 1000), 1.0)
        far = cells.view_cells(flat, SIZE, (1000, 1000), 0.5)
        self.assertTrue(set(near) < set(far))
        self.assertGreater(len(far), 3.5 * len(near))

    def test_raised_rectangle_moves_only_its_own_cells(self):
        plain = set(cells.view_cells(flat, SIZE, (1000, 1000), 1.0))
        up = set(cells.view_cells(flat, SIZE, (1000, 1000), 1.0, raised=[(990, 990, 20, 20, 10)]))
        for x, y in plain ^ up:
            self.assertTrue(990 <= x < 1010 and 990 <= y < 1010)
        self.assertNotEqual(plain, up)

    def test_cells_off_the_map_are_left_out(self):
        got = cells.view_cells(flat, (16, 16), (0, 0), 1.0)
        self.assertTrue(got and all(0 <= x < 16 and 0 <= y < 16 for x, y in got))

    def test_digest_is_the_sorted_lines(self):
        want = hashlib.sha256(b"2,9\n10,1\n10,2").hexdigest()
        self.assertEqual(cells.digest([(10, 2), (2, 9), (10, 1)]), want)

    def test_odd_zoom_is_refused(self):
        with self.assertRaises(ValueError):
            cells.view_cells(flat, SIZE, (1000, 1000), 0.55)


class CourseCells(unittest.TestCase):
    COURSE = {
        "view": {"width": 1216, "height": 624},
        "jumps": {"cells": [[1000, 1000], [1200, 1300]]},
        "edits": [
            {"name": "raise", "op": "land_z", "delta": 5, "rect": [990, 990, 32, 32]},
            {"name": "paint", "op": "land_id", "id": 3, "rect": [990, 990, 64, 64]},
        ],
    }

    def test_every_jump_and_edit_and_each_edit_keeps_its_result(self):
        result = cells.course_cells(flat, SIZE, self.COURSE, 1.0, grass)
        self.assertEqual(len(result["jumps"]), 2)
        self.assertEqual([(e["name"], e["op"]) for e in result["edits"]],
                         [("raise", "do"), ("raise", "undo"), ("raise", "redo"),
                          ("paint", "do"), ("paint", "undo"), ("paint", "redo")])
        do, undo, redo, paint_do, paint_undo, _ = result["edits"]
        self.assertEqual(do["cells_sha256"], redo["cells_sha256"])
        self.assertNotEqual(do["cells_sha256"], undo["cells_sha256"])
        self.assertEqual(do["target"], [1005, 1005])
        # The raise stays while the paint is done and undone.
        self.assertEqual(paint_do["cells_sha256"], paint_undo["cells_sha256"])
        plain = cells.view_cells(flat, SIZE, (1021, 1021), 1.0)
        self.assertNotEqual(paint_do["cells_sha256"], cells.digest(plain))
        for e in result["jumps"] + result["edits"]:
            self.assertEqual(e["count"], len(e["cells"]))
            self.assertEqual(e["cells_sha256"], cells.digest(e["cells"]))

    def test_void_land_is_counted_in_the_state_of_the_moment(self):
        def land(x, y):
            # A patch in the first jump's view, and one the paint covers, outside every jump's.
            return 2 if x == y and (995 <= x < 1000 or 1015 <= x < 1020) else 3

        result = cells.course_cells(flat, SIZE, self.COURSE, 1.0, land)
        self.assertEqual([j["no_draw_land"] for j in result["jumps"]], [5, 0])
        self.assertEqual(result["jumps"][0]["void_cells"], [[x, x, 2] for x in range(995, 1000)])
        paint_do, paint_undo, paint_redo = result["edits"][3:]
        self.assertEqual((paint_do["no_draw_land"], paint_undo["no_draw_land"], paint_redo["no_draw_land"]), (0, 5, 0))

    def test_static_counts_follow_the_course(self):
        edits = [{"name": name, "op": op, "cells": [[1000, 1000]]}
                 for name, op in (("add", "add_static"), ("delete", "delete_statics"))]
        rows = cells.course_cells(flat, SIZE, dict(self.COURSE, edits=edits), 1.0, grass)["edits"]
        self.assertEqual([row["static_counts"][row["cells"].index([1000, 1000])] for row in rows], [1, 0, 1, 0, 1, 0])

    def test_edit_cells_of_a_line(self):
        line = {"line": {"from": [1500, 1650], "to": [1531, 1650]}}
        self.assertEqual(len(cells.edit_cells(line)), 32)
        self.assertEqual(cells.edit_target(line), (1515, 1650))


if __name__ == "__main__":
    unittest.main()
