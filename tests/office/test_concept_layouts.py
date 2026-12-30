"""Check concept alternatives from actual linework, without loading AutoCAD."""
from itertools import product
from pathlib import Path
import sys
import unittest

sys.path.insert(0, str(Path(__file__).resolve().parent))
from cross_views import Scene, review
from geometry_audit import Audit, Model
from layouts import BAY, CANOPIES, CENTRES, EDGE, ENTRIES, ITEM, Params, layouts


def cases():
    for dimensions in ((1500, 3840, 1800), (1800, 3600, 1500), (2100, 3360, 900)):
        for variant in product(ENTRIES, CANOPIES, (False, True)):
            yield dimensions + variant


class ConceptLayouts(unittest.TestCase):
    def test_input(self):
        for key, bad in (("entry", [-2, 2, True, 1.0]), ("canopy", [0, 4100, 4200.0]),
                         ("paired", [0, 1, "false", None])):
            for value in bad:
                with self.assertRaises(ValueError):
                    Params(**{key: value})

    def test_geometry_audit(self):
        report = Audit().run(cases())
        self.assertEqual(report["checked"]["sets"], 36)
        self.assertEqual(report["findings"], {})

    def test_cross_views_and_desks(self):
        for values in cases():
            with self.subTest(values=values):
                p = Params(*values)
                sheets = layouts(p)
                views = {key: Scene.read(s.items, s.blocks) for key, s in sheets.items()}
                report = review(views)
                self.assertEqual(report["entrance"]["setback"], p.setback)
                self.assertEqual(report["roof"]["pipeX"], list(p.drains))
                cx = 14400 + 4800 * p.entry
                self.assertEqual(list(views["plan"].double_doors(True)), [(cx-1050, cx+1050, p.setback)])
                # Five desk pairs. Prevent the two workstations from staying
                # in the shifted lobby after an office moves into the old bay.
                plan = Model(sheets["plan"])
                desks = sorted(((x + u) / 2, (y + v) / 2) for _, layer, (x, y, u, v) in plan.boxes
                               if layer == ITEM and (u - x, v - y) == (1440, 660))
                rooms = [(c, 2610) for c in CENTRES[:-1] if abs(c - cx) > BAY]
                rooms.extend([(7200, 15000), (21600, 15000)])
                self.assertEqual(desks, sorted((x + dx, y) for x, y in rooms for dx in (-790, 790)))
                self.assertEqual(sheets["plan"].edit["start"], [cx - 4100, 3510, 0])
                self.assertEqual(sheets["front"].edit["start"], [cx - p.canopy // 2, 2840, 0])
                eaves = [(x, u) for _, layer, (x, y), (u, v) in plan.lines
                         if layer == EDGE and y == v == p.setback - 1500]
                if p.canopy == 4200:
                    self.assertEqual((eaves[0][0], eaves[-1][1]), (cx - 2100, cx + 2100))
                    self.assertTrue(all(a < b < c for (a, b), (c, _) in zip(eaves, eaves[1:])))
                else:
                    self.assertFalse(eaves)

    def test_cladding_preserves_windows(self):
        for entry, width in product(ENTRIES, (1500, 1800, 2100)):
            plain = layouts(Params(entry=entry, window=width))
            p = Params(entry=entry, window=width, paired=True)
            paired = layouts(p)
            for key in ("plan", "section", "stair", "roof"):
                self.assertEqual(plain[key].items, paired[key].items)
            old, new = plain["front"], paired["front"]
            self.assertEqual(old.blocks, new.blocks)
            before, after = (set(map(tuple, s.items)) for s in (old, new))
            self.assertTrue(before < after)
            joints = []
            for item in after - before:
                line = dict(item)
                self.assertEqual((line[0], line[8]), ("LINE", EDGE))
                x, y, _ = line[10]
                u, v, _ = line[11]
                self.assertEqual(y, v)
                self.assertFalse(any(x < pipe + 55 and u > pipe - 55 for pipe in p.drains))
                joints.append((x, u, y))
            for level, side in product(range(1, 5), (900, 2700)):
                z = level * p.storey + side
                for mid in (4800, 14400, 24000):
                    spans = sorted((x, u) for x, u, y in joints if y == z and abs(x - mid) < 2400)
                    self.assertEqual((spans[0][0], spans[-1][1]),
                                     (mid - 2400 + width // 2, mid + 2400 - width // 2))
                    self.assertEqual(sum(u - x for x, u in spans), 4800 - width - 110 * (mid in p.drains))
            self.assertEqual(len(joints), 8 * (3 + (14400 in p.drains)))


if __name__ == "__main__":
    unittest.main()
