"""In-memory parameter and script checks. Does not start AutoCAD or read drawings."""
import gzip
import itertools
from pathlib import Path
import sys
import unittest

sys.path.insert(0, str(Path(__file__).resolve().parent))
from layouts import CUT, EDGE, GRID, ITEM, NOTE, WINDOW_WIDTHS, STOREY_HEIGHTS, SETBACKS, Params, layouts
from geometry_audit import Audit, HostBounds, Model, txt_box
from native_sheet import native_sheet
from cross_views import Scene, Mismatch, review
from make_office import creation, verification
from pack import MAGIC, build, encode


def model_lines(sheet):
    return {(q[8], q[10][:2], q[11][:2]) for e in sheet.items if (q := dict(e))[0] == "LINE"}


class OfficeTests(unittest.TestCase):
    def test_wall_outlines_and_axes(self):
        """Use real strokes to recover the room boundaries, including T joints."""
        for entry, setback, window in itertools.product((-1, 0, 1), (900, 1500, 1800), (1500, 1800, 2100)):
            sheets = layouts(Params(entry=entry, setback=setback, window=window))
            for key in ("plan", "stair"):
                s = sheets[key]
                view = Scene.read(s.items, s.blocks)
                self.assertCountEqual([b[1:] for b in view.boxes if b[0] == CUT], s.wall_footprints)
                # A wall face must be a single maximal run between corners.
                intervals = {}
                for layer, x, y, u, v in view.lines:
                    if layer != CUT or (x != u and y != v):
                        continue
                    axis = (x == u, x if x == u else y)
                    a, b = sorted((y, v) if x == u else (x, u))
                    for c, d in intervals.setdefault(axis, []):
                        self.assertLess(min(b, d), max(a, c), (entry, key, axis, a, b, c, d))
                    intervals[axis].append((a, b))
            for key in ("plan", "roof", "stair"):
                grid = [(a, b) for layer, a, b in model_lines(sheets[key]) if layer == GRID]
                vertical = [(x, min(y, v), max(y, v)) for (x, y), (u, v) in grid if x == u]
                horizontal = [(y, min(x, u), max(x, u)) for (x, y), (u, v) in grid if y == v]
                origins = [0, 7600, 15200] if key == "stair" else [0]
                width, height = (4800, 7800) if key == "stair" else (28800, 18000)
                stations = [0, 7680] if key == "stair" else [120, 7800, 10200, 17880]
                self.assertCountEqual([x for x, y, v in vertical if y < 0 and v > height],
                                      [o+x for o in origins for x in range(0, width+1, 4800)])
                for origin in origins:
                    self.assertCountEqual([y for y, x, u in horizontal if x < origin and u > origin+width],
                                          stations)
            self.assertFalse(any(layer == GRID for layer, *_ in model_lines(sheets["section"])))

    def test_untrimmed_wall_and_missing_jamb(self):
        plan = layouts(Params())["plan"]
        # Reintroducing one of the old 240 mm end caps leaves a T seam.
        plan.line(CUT, 4680, 240, 4920, 240)
        with self.assertRaisesRegex(Mismatch, "OPEN-WALL-JOINT"):
            Scene.read(plan.items, plan.blocks)
        plan.items.pop()
        jamb = next(item for item in plan.items if dict(item)[8] == CUT and dict(item)[0] == "LINE"
                    and dict(item)[10] == (13350, 1500, 0) and dict(item)[11] == (13350, 1740, 0))
        plan.items.remove(jamb)
        with self.assertRaisesRegex(Mismatch, "OPEN-WALL-JOINT"):
            Scene.read(plan.items, plan.blocks)

    def test_corridor_measurements(self):
        for storey in STOREY_HEIGHTS:
            sheets = layouts(Params(1800, storey, 1500))
            scenes = {name: Scene.read(s.items, s.blocks) for name, s in sheets.items()}
            cut = review(scenes)["cut"]
            self.assertEqual((cut["corridorWidth"], cut["ceilingHeight"]), (2160, 2700))

    def test_audit_detects_regressions(self):
        """Prove that the checks fail on specific, otherwise packable primitives."""
        p = Params()
        sheets = layouts(p)
        plan = sheets["plan"]
        plan.line(ITEM, 11800, 16180, 11800, 17760)  # partition into a jamb-free opening
        plan.box(ITEM, 17100, 17405, 17500, 17760)   # plumbing drawn across a window
        plan.box(ITEM, 1350, 7020, 1550, 7220)       # inside a quarter-circle, clear of the arc
        plan.line(NOTE, 1700, 5300, 3100, 5300)      # cuts the ADMIN label
        sheets["front"].line(EDGE, 12600, 0, 16200, 0)
        # Project a full return handrail through the next cut stair's material.
        sheets["section"].line(EDGE, 2420, 2750, 5500, 4550)
        views = {key: Model(sheet) for key, sheet in sheets.items()}
        audit = Audit()
        audit.case = (p.window, p.storey, p.setback)
        audit.labels(views["plan"], "plan", "g0000")
        audit.doors(views["plan"], "plan")
        audit.openings(p, sheets, views)
        audit.section(p, views)
        expected = {"partition-at-window", "fixture-on-window-line", "door-swing",
                    "text-line", "duplicate-threshold", "hidden-return-through-cut"}
        self.assertTrue(expected.issubset(audit.findings), audit.findings)

    def test_measured_text_not_aligned(self):
        """The original issue put AlignmentPoint at a box corner, not at its centre."""
        plan = Model(layouts(Params())["plan"])
        measured = {}
        for i, text in plan.labels.items():
            x, y = text[11][:2]
            a, b, c, d = txt_box(text)
            if text[1] == "ADMIN":
                a, b, c, d = x, y, x + c - a, y + d - b
            measured["g0000", i] = (str(i), "txt", text[1], x, y, text[40], text[50], a, b, c, d)
        audit = Audit(measured)
        audit.case = (1800, 3600, 1500)
        audit.labels(plan, "plan", "g0000")
        self.assertFalse(measured)
        self.assertEqual(audit.findings["off-centre-text"]["events"], 1)

    def test_native_label_map_and_dimension_strokes(self):
        source = layouts(Params())["plan"]
        target = native_sheet(0, source)
        measured = HostBounds()
        tag = "g0000"
        for i, item in enumerate(target.items):
            obj = dict(item)
            if obj[0] not in ("TEXT", "DIMENSION"):
                continue
            text = dict(source.items[target.sources[i]])
            row = (str(i), "txt", text[1], *text[11][:2], text[40], text[50], *txt_box(text))
            if obj[0] == "DIMENSION":
                a, b = obj[13][:2], obj[14][:2]
                x, y = obj[10][:2]
                u, v = ((x, a[1]), (x, b[1])) if obj[50] else ((a[0], y), (b[0], y))
                row += (obj[42], *a, *u, *b, *v, *u, *v)
            measured[tag, i] = row
        key = next(k for k, row in measured.items() if len(row) > 11)
        self.assertNotEqual(key[1], target.sources[key[1]])
        row = measured[key]
        measured[key] = row[:11] + (row[11] + 1,) + row[12:]
        with self.assertRaisesRegex(ValueError, "Wrong measured distance"):
            measured.match(source, 0, Model(source), tag)
        # A stroke through the actual dimension's centre must be reported,
        # even when all the dimension lines in the preview are still clear.
        x, y = row[3:5]
        measured[key] = row + (x - 10, y, x + 10, y)
        model = Model(source)
        ordinals = measured.match(source, 0, model, tag)
        audit = Audit(measured)
        audit.case = (1800, 3600, 1500)
        audit.labels(model, "plan", tag, ordinals)
        self.assertFalse(measured)
        self.assertEqual(audit.checks["native dimension labels"], 11)
        self.assertTrue(any(event[2] == str(key[1]) for event in audit.findings["text-line"]["examples"]))

    def test_geometry(self):
        cases = 0
        for width, height, setback in itertools.product(WINDOW_WIDTHS, STOREY_HEIGHTS, SETBACKS):
            with self.subTest(width=width, height=height, setback=setback):
                p = Params(width, height, setback)
                sheets = layouts(p)
                self.assertEqual(set(sheets), {"plan", "section", "front", "stair", "roof"})
                plan, front = sheets["plan"], sheets["front"]
                self.assertEqual([w["base"] for w in plan.windows],
                                 [0, 0, setback, setback, 0, 0] + [17760] * 6)
                self.assertEqual([w["base"] for w in front.windows],
                                 [i * height + 900 for i in range(5) for _ in range(6)])
                left = [2400 + i * 4800 - width // 2 for i in range(6)]
                self.assertEqual([w["left"] for w in plan.windows], left * 2)
                self.assertEqual([w["left"] for w in front.windows], left * 5)
                self.assertLess(left[2] + width, 13350)
                self.assertGreater(left[3], 15450)
                self.assertTrue(left[0] < sheets["section"].metrics["sectionX"] < left[0] + width)
                self.assertEqual(front.metrics["roofLevel"], 5 * height)
                self.assertEqual(sheets["section"].metrics["roofLevel"], sheets["roof"].metrics["roofLevel"])
                self.assertEqual(sheets["stair"].metrics["rise"] * 24, height)
                stair = model_lines(sheets["stair"])
                section = model_lines(sheets["section"])
                # The east-facing section contains no inferred furniture profile.
                levels = [i * height + 2700 for i in range(5)]
                self.assertEqual({line for line in section if line[0] == ITEM},
                                 {(ITEM, (10080, z), (7920, z)) for z in levels})
                edit = sheets["section"].edit
                self.assertEqual((edit["start"], edit["end"]), ([10080, 2700, 0], [7920, 2700, 0]))
                self.assertTrue(2100 < 2700 - abs(edit["delta"][1]) < 2700 + abs(edit["delta"][1]) < height - 480)
                for i in range(12):
                    y = 12500 + i * 280
                    z = i * (height // 24)
                    self.assertIn((CUT, (18000-y, z), (18000-y, z + height // 24)), section)
                    right = (EDGE, (2500, y - 10200), (4680, y - 10200))
                    self.assertIn(right, stair)
                for x in sheets["roof"].metrics["drainX"]:
                    self.assertIn((EDGE, (x - 55, 120), (x - 55, 5 * height)), model_lines(front))
                for sheet in sheets.values():
                    target = sheet.edit
                    entity = dict(sheet.items[target["index"]])
                    self.assertEqual((entity[0], entity[8]), ("LINE", ITEM))
                    self.assertEqual(list(entity[10]), target["start"])
                    self.assertEqual(list(entity[11]), target["end"])
                    self.assertTrue(any(target["delta"]))
                cases += 1
        self.assertEqual(cases, 210)

    def test_script_boundaries(self):
        for p in [Params(), Params(1500, 3840, 1800), Params(2100, 3360, 900)]:
            for s in layouts(p).values():
                handles = [format(256 + i, "X") for i in range(len(s.items))]
                create = list(creation(s))
                verify = list(verification(s, handles))
                self.assertEqual(sum("OFFICE_ID " in cmd for cmd in create), len(handles))
                self.assertEqual(sum("handent " in cmd for cmd in verify), len(handles))
                for cmd in create + verify:
                    self.assertTrue(cmd.isascii() and "\n" not in cmd and "\r" not in cmd)
                self.assertNotIn("QSAVE", "".join(verify))
                self.assertEqual(s.describe(handles)["edit"]["handle"], handles[s.edit["index"]])

    def test_reject_invalid_geometry(self):
        for args in [(2400, 3600, 1500), (1800, 3570, 1500), (1800, 3600, 0), (1800.0, 3600, 900)]:
            with self.assertRaises(ValueError):
                Params(*args)

    def test_embedded_resource(self):
        data, (variants, drawings, primitives) = build()
        self.assertEqual(variants, 210)
        self.assertLess(drawings, variants * 5)
        self.assertLess(primitives, 10000)
        self.assertLess(len(data), 64 * 1024)
        self.assertEqual(data, build()[0])
        raw = gzip.decompress(data)
        self.assertTrue(raw.startswith(MAGIC))
        for forbidden in (b"NETLOAD", b".dwg", b".dwt", b"(command ", b"(entmake "):
            self.assertNotIn(forbidden, raw)
        for bad in [[(0, "SCRIPT"), (8, "0")], [(0, "LINE"), (8, "unregistered")],
                    [(0, "TEXT"), (8, "0"), (72, 1), (73, 2), (1, "invalid\nlabel")]]:
            with self.assertRaises(ValueError):
                encode(bad)


if __name__ == "__main__":
    unittest.main()
