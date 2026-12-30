"""Audit only the synthetic office geometry. No structural or regulatory assessment.

Run python -I -B tests/office/geometry_audit.py [--bounds <sweep-dir>/bounds.tsv].
Without AutoCAD, labels use the stock txt.shx metrics for this ASCII fixture only.
The optional measurements are matched to every sheet, entity ordinal and label.
"""

from __future__ import annotations

import argparse
from collections import defaultdict
from itertools import combinations, product
import json
from math import atan2, cos, hypot, isfinite, pi, sin, sqrt, tau
from pathlib import Path
import sys

sys.path.insert(0, str(Path(__file__).resolve().parent))
from layouts import (
    BAY,
    C1,
    C2,
    CUT,
    DEPTH,
    DRAINS,
    EDGE,
    FLIGHT,
    HATCH,
    ITEM,
    NOTE,
    OPEN,
    Params,
    REAR,
    SETBACKS,
    START,
    STEPS,
    STOREY_HEIGHTS,
    TREAD,
    TURN,
    WALL,
    WELL,
    WINDOW_WIDTHS,
    layouts,
)

EPS = 1e-6
ORDER = ("plan", "section", "front", "stair", "roof")
SAMPLES = ((1800, 3600, 1500), (2100, 3360, 900))


def require(value, label):
    if not value:
        raise ValueError(label)


class HostBounds(dict):
    """Rows are indexed by actual model-space ordinal, including DIMENSIONs."""

    def match(self, sheet, slot, model, tag):
        from native_sheet import native_sheet

        target = native_sheet(slot, sheet)
        # Replace preview strokes with the lines and ticks from the stored
        # anonymous dimension blocks. Keep the source indices of all other ink.
        replaced = {i for start, stop, *_ in sheet.dim_specs for i in range(start, stop)}
        model.lines[:] = [line for line in model.lines if line[0] not in replaced]
        ordinals = {}
        for i, item in enumerate(target.items):
            obj = dict(item)
            if obj[0] not in ("TEXT", "DIMENSION"):
                continue
            source = target.sources[i]
            require(source in model.labels and source not in ordinals, f"Bad preview index {tag}/{i}")
            ordinals[source] = i
            row = self.get((tag, i))
            require(row is not None, f"Missing measured label {tag}/{i}")
            if obj[0] == "TEXT":
                require(len(row) == 11, f"Wrong label type {tag}/{i}")
                continue
            require(len(row) >= 24 and (len(row) - 12) % 4 == 0, f"Missing dimension strokes {tag}/{i}")
            measurement, *strokes = row[11:]
            require(abs(measurement - obj[42]) < EPS, f"Wrong measured distance {tag}/{i}")
            for j in range(0, len(strokes), 4):
                x, y, u, v = strokes[j:j + 4]
                model.lines.append((source, NOTE, (x, y), (u, v)))
        require(ordinals.keys() == model.labels.keys(), f"Incomplete label map {tag}")
        return ordinals


def bounds_file(path):
    rows = HostBounds()
    with path.open(encoding="utf-8-sig") as contents:
        for line in contents:
            if line.strip() == "DONE":
                require(not contents.read().strip(), "Trailing data")
                return rows
            sheet, index, handle, font, label, *values = line.rstrip("\r\n").split("\t")
            key = sheet, int(index)
            numbers = tuple(map(float, values))
            require(key not in rows and len(numbers) >= 8 and all(map(isfinite, numbers)), "Duplicate or malformed bound")
            rows[key] = (handle, font, label, *numbers)
    raise ValueError("Incomplete AutoCAD measurements")


def txt_box(t):
    # One em is six drawing units in this fixed sample font. Account for side bearings.
    width = sum({"1": 4, "0": 5, "I": 4, "W": 8, "V": 8, ".": 2}.get(c, 6) for c in t[1]) - 2
    x, y = t[11][:2]
    a, b = width * t[40] / 12, t[40] / 2
    if t[50]:
        require(abs(t[50] - pi / 2) < EPS, "Unexpected text rotation")
        a, b = b, a
    return x - a, y - b, x + a, y + b


def overlap(a, b):
    return max(a[0], b[0]) < min(a[2], b[2]) - EPS and max(a[1], b[1]) < min(a[3], b[3]) - EPS


def line_in_box(p, q, box):
    """Clip to an open rectangle, ignoring mere endpoint contact."""
    x, y = p
    u, v = q
    a, b, c, d = box
    if max(x, u) <= a + EPS or min(x, u) >= c - EPS or max(y, v) <= b + EPS or min(y, v) >= d - EPS:
        return False
    if x == u or y == v:
        return True
    s, t = sorted(((a - x) / (u - x), (c - x) / (u - x)))
    f, g = sorted(((b - y) / (v - y), (d - y) / (v - y)))
    return max(0, s, f) < min(1, t, g) - EPS


def arc_in_box(arc, box):
    x, y, r, start, end = arc
    a, b, c, d = box
    if not overlap((x - r, y - r, x + r, y + r), box):
        return False
    # Break at every rectangle edge and test each interval on the visible arc.
    span = (end - start) % tau or tau
    split = {0, span}
    for dx in (a - x, c - x):
        if abs(dx) <= r:
            for sign in (-1, 1):
                split.add((atan2(sign * sqrt(r * r - dx * dx), dx) - start) % tau)
    for dy in (b - y, d - y):
        if abs(dy) <= r:
            for sign in (-1, 1):
                split.add((atan2(dy, sign * sqrt(r * r - dy * dy)) - start) % tau)
    ds = sorted(t for t in split if t <= span)
    for s, t in zip(ds, ds[1:]):
        theta = start + (s + t) / 2
        if a + EPS < x + r * cos(theta) < c - EPS and b + EPS < y + r * sin(theta) < d - EPS:
            return True
    return False


class Model:
    def __init__(self, sheet):
        self.lines, self.boxes, self.arcs, self.labels = [], [], [], {}
        # Clearances concern solid wall areas. The actual outline is measured
        # independently in cross_views, including jambs and stair sides.
        self.boxes.extend((-n, CUT, box) for n, box in enumerate(sheet.wall_footprints, 1))
        for i, item in enumerate(sheet.items):
            t = dict(item)
            if t[0] == "INSERT":
                require((t[41], t[42], t[43], t[50]) == (1, 1, 1, 0), "Unsupported block transform")
                for member in sheet.blocks[t[2]]:
                    self.add(i, member, *t[10][:2], t[8])
            else:
                self.add(i, item, 0, 0, t[8])

    def add(self, index, item, dx, dy, layer):
        t = dict(item)

        def point(p):
            return p[0] + dx, p[1] + dy

        x, y = point(t[10])
        if t[0] == "TEXT":
            self.labels[index] = t
        elif t[0] == "LINE":
            self.lines.append((index, layer, (x, y), point(t[11])))
        elif t[0] == "LWPOLYLINE":
            pts = [point(p) for k, p in item if k == 10]
            self.boxes.append((index, layer, (*pts[0], *pts[2])))
            for a, b in zip(pts, pts[1:] + pts[:1]):
                self.lines.append((index, layer, a, b))
        elif t[0] in ("ARC", "CIRCLE"):
            self.arcs.append((index, layer, (x, y, t[40], t.get(50, 0), t.get(51, tau))))
        else:
            raise ValueError(t[0])


class Audit:
    def __init__(self, measured=None):
        self.measured = measured
        self.checks = defaultdict(int)
        self.findings = {}
        self.minimum = {}

    def flag(self, code, *evidence):
        entry = self.findings.setdefault(code, dict(events=0, cases=set(), examples=[]))
        entry["events"] += 1
        entry["cases"].add(self.case)
        if len(entry["examples"]) < 3:
            entry["examples"].append([self.case, *evidence])

    def gap(self, key, value):
        self.minimum[key] = min(value, self.minimum.get(key, value))
        if value < -EPS:
            self.flag(key, value)

    def labels(self, model, name, tag, ordinals=None):
        boxes = []
        for i, t in model.labels.items():
            self.checks["labels"] += 1
            box = txt_box(t)
            handle = str(i)
            if self.measured is not None:
                row = self.measured.pop((tag, i if ordinals is None else ordinals[i]))
                handle, font, label, x, y, h, angle, *bounds = row[:11]
                dimension = len(row) > 11
                if dimension:
                    self.checks["native dimension labels"] += 1
                require(
                    label == t[1]
                    and all(abs(a - b) < EPS for a, b in zip((x, y, h, angle), (*t[11][:2], t[40], t[50]))),
                    f"Wrong text {tag}/{i}",
                )
                require(bounds[0] < bounds[2] and bounds[1] < bounds[3], "Invalid text extents")
                # The slash in the fixed subtitles projects 1/14 em below the
                # nominal centre in SIMPLEX. Use the unmodified box for clashes.
                drop = h / 14 if font.lower() == "simplex.shx" and "/" in label else 0
                if max(abs((bounds[0] + bounds[2]) / 2 - x), abs((bounds[1] + bounds[3]) / 2 - y + drop)) > 1:
                    self.flag("off-centre-text", name, handle, label, [x, y], bounds)
                if not dimension and font.lower() in ("txt", "txt.shx") and any(abs(a - b) > EPS for a, b in zip(box, bounds)):
                    self.flag("txt-bounds-differ", name, handle, label, box, bounds)
                box = bounds
            for other, label, bounds in boxes:
                if overlap(box, bounds):
                    self.flag("text-text", name, handle, t[1], other, label)
            boxes.append((handle, t[1], box))
            for j, layer, a, b in model.lines:
                if line_in_box(a, b, box):
                    self.flag("text-line", name, handle, t[1], box, j, layer, a, b)
            for j, layer, arc in model.arcs:
                if arc_in_box(arc, box):
                    self.flag("text-arc", name, handle, t[1], box, j, layer, arc)

    def doors(self, model, name):
        barriers = [(i, box) for i, layer, box in model.boxes if layer in (CUT, ITEM, EDGE)]
        barriers.extend(
            (i, (min(x, u), min(y, v), max(x, u), max(y, v)))
            for i, layer, (x, y), (u, v) in model.lines
            if layer in (ITEM, EDGE) and (x == u or y == v)
        )
        swings = []
        for i, layer, arc in model.arcs:
            if layer != OPEN:
                continue
            self.checks["door leaves"] += 1
            x, y, radius, start, end = arc
            require(abs((end - start) % tau - pi / 2) < EPS, "Expected a quarter circle")
            sa, sb = (1 if f(start + pi / 4) > 0 else -1 for f in (cos, sin))
            far_x, far_y = x + radius * sa, y + radius * sb
            swings.append((i, x, y, radius, (min(x, far_x), min(y, far_y), max(x, far_x), max(y, far_y))))
            leaf = [
                b
                for _, kind, a, b in model.lines
                if kind == OPEN and a == (x, y) and b in ((x, far_y), (far_x, y))
            ]
            if len(leaf) != 1:
                self.flag("arc-without-leaf", name, i, arc)
            elif leaf[0][0] == x:
                # Test slightly inside the jamb depth, not on the wall's boundary.
                for j, kind, (a, b, c, d) in model.boxes:
                    if kind == CUT and b < y - sb < d and min(c, max(x, far_x)) > max(a, min(x, far_x)) + EPS:
                        self.flag("closed-door-in-wall", name, i, j)
            for j, (a, b, c, d) in barriers:
                x0, x1 = sorted(((a - x) * sa, (c - x) * sa))
                y0, y1 = sorted(((b - y) * sb, (d - y) * sb))
                if x1 > EPS and y1 > EPS and hypot(max(0, x0), max(0, y0)) < radius - EPS:
                    self.flag("door-swing", name, i, j, arc, [a, b, c, d])
            for j, sublayer, (u, v, r, _, _) in model.arcs:
                if sublayer == ITEM:
                    # Distance to the nearest point of the quarter-disc.
                    a, b = (u - x) * sa, (v - y) * sb
                    d = hypot(min(a, 0), min(b, 0))
                    d = hypot(d, max(0, hypot(max(a, 0), max(b, 0)) - radius))
                    self.gap("door-to-round-fixture", d - r)
        for (i, x, y, r, one), (j, u, v, s, two) in combinations(swings, 2):
            if overlap(one, two) and hypot(x - u, y - v) < r + s - EPS:
                self.flag("overlapping-door-envelopes", name, i, j)

    def openings(self, p, sheets, views):
        plan, front = views["plan"], views["front"]
        walls = [box for _, layer, box in plan.boxes if layer == CUT]
        for a, b in combinations(walls, 2):
            if overlap(a, b):
                self.flag("wall-wall", a, b)
        for i, layer, box in plan.boxes:
            if layer == ITEM and any(overlap(box, wall) for wall in walls):
                self.flag("fixture-wall", i, box)
        for w in sheets["plan"].windows:
            self.checks["plan windows"] += 1
            i, x, y = w["index"], w["left"], w["base"]
            r = x + w["width"]
            symbol = {(a, b) for j, kind, a, b in plan.lines if j == i and kind == OPEN}
            expected = {((x, d), (r, d)) for d in (y, y + 80, y + 160, y + WALL)}
            expected.add((((x + r) / 2, y), ((x + r) / 2, y + WALL)))
            if symbol != expected:
                self.flag("wrong-plan-symbol", i, x, y)
            if any(overlap((x, y, r, y + WALL), wall) for wall in walls):
                self.flag("window-wall", i, x, y)
            if not (
                any(b == y and u == x and v == y + WALL for a, b, u, v in walls)
                and any(b == y and a == r and v == y + WALL for a, b, u, v in walls)
            ):
                self.flag("missing-jamb", i, x, y)
            for j, layer, (a, b), (u, v) in plan.lines:
                if layer != ITEM:
                    continue
                if a == u and x < a < r and y in (b, v):
                    self.flag("partition-at-window", i, j, a, y)
                if b == v == y and min(r, max(a, u)) > max(x, min(a, u)):
                    self.flag("fixture-on-window-line", i, j, a, y, min(r, max(a, u)) - max(x, min(a, u)))
        for w in sheets["front"].windows:
            self.checks["elevation windows"] += 1
            x, y = w["left"], w["base"]
            box = x, y, x + w["width"], y + p.glass
            if (w["index"], OPEN, box) not in front.boxes:
                self.flag("wrong-elevation-frame", w["index"], box)
            for j, layer, a, b in front.lines:
                if layer == EDGE and line_in_box(a, b, box):
                    self.flag("facade-line-in-window", w["index"], j, box, a, b)
        for i, layer, (x, y), (u, v) in front.lines:
            if layer == OPEN and y == v == 0:
                for j, kind, (a, b), (c, d) in front.lines:
                    if kind == EDGE and b == d == 0:
                        length = min(max(x, u), max(a, c)) - max(min(x, u), min(a, c))
                        if length > EPS:
                            self.flag("duplicate-threshold", i, j, length)
        # The plan, elevation and roof must share the same front drain positions.
        downpipes = sorted(
            a[0] for _, kind, a, b in front.lines if kind == EDGE and a[1] == 120 and b[1] == p.roof
        )
        outlets = sorted(
            x for _, kind, (x, y, r, _, _) in views["roof"].arcs if kind == OPEN and y < DEPTH / 2
        )
        expected = {-1: (600, 14400, 20400, 28200), 0: DRAINS, 1: (600, 8400, 14400, 28200)}
        if downpipes != [x + dx for x in outlets for dx in (-55, 55)] or outlets != list(expected[p.entry]):
            self.flag("pipe-registration", downpipes, outlets)
        cx = (3 + p.entry) * BAY
        if any(abs(x - cx) < BAY - 120 + 55 for x in outlets):
            self.flag("pipe-in-recess", outlets, cx)
        canopies = [box for _, layer, box in front.boxes if layer == EDGE]
        if canopies != [(cx - p.canopy // 2, 2760, cx + p.canopy // 2, 2960)]:
            self.flag("canopy-placement", cx, p.canopy, canopies)

    def rooms(self, p, views):
        # Check that each label sits in its intended room, even if moved into
        # empty white space in a neighbouring room without crossing a line.
        plan = [(t[1], *t[11][:2]) for t in views["plan"].labels.values()]
        section = [(t[1], *t[11][:2]) for t in views["section"].labels.values()]

        def inside(source, word, a, b, c, d):
            self.checks["room labels"] += 1
            if sum(1 for key, x, y in source if key == word and a < x < c and b < y < d) != 1:
                self.flag("room-at-wrong-location", word, [a, b, c, d])

        west, east = 2 + p.entry, 4 + p.entry
        for i in range(6):
            if west <= i < east:
                continue
            label = "ADMIN" if i == 0 else "MEETING" if i == 5 else "OFFICE"
            inside(plan, label, i * BAY + 120, WALL, (i + 1) * BAY - 120, C1 - 120)
        for i, label in enumerate(("OFFICE", "WOMEN", "MEN", "OFFICE"), 1):
            inside(plan, label, i * BAY + 120, C2 + 120, (i + 1) * BAY - 120, REAR)
        inside(plan, "LOBBY", west * BAY + 120, p.setback + WALL, east * BAY - 120, C1 - 120)
        inside(plan, "CORRIDOR", 120, C1 + 120, 6 * BAY - 120, C2 - 120)
        for i in range(p.levels):
            low, high = i * p.storey, (i + 1) * p.storey - p.slab
            inside(section, "ADMIN" if not i else "OFFICE", DEPTH - C1 + 120, low, DEPTH - WALL, high)
            inside(section, "CORRIDOR", DEPTH - C2 + 120, low, DEPTH - C1 - 120, high)

    def stairs(self, p, views):
        plan, detail = views["plan"], views["stair"]
        # Direct comparison of both plan stair runs to the first-floor detail.
        symbols = {
            (a, b)
            for _, kind, a, b in detail.lines
            if kind == EDGE
            and 120 <= a[0] <= BAY - 120
            and 120 <= b[0] <= BAY - 120
            and START - C2 <= a[1] <= TURN - C2
            and START - C2 <= b[1] <= TURN - C2
        }
        for x in (0, 5 * BAY):
            pattern = {
                ((a - x, b - C2), (c - x, d - C2))
                for _, kind, (a, b), (c, d) in plan.lines
                if kind == EDGE
                and x + 120 <= a <= x + BAY - 120
                and x + 120 <= c <= x + BAY - 120
                and START <= b <= TURN
                and START <= d <= TURN
            }
            if not symbols or symbols != pattern:
                self.flag("stair-to-plan", x)
            treads = [
                (a, b, c)
                for _, kind, (a, b), (c, d) in plan.lines
                if kind == EDGE
                and b == d
                and x <= a < c <= x + BAY
                and START <= b <= TURN
                and c - a == FLIGHT
            ]
            left, right = sorted((a, c) for a, b, c in treads if b == START)
            wall_x = sorted(
                (a, c)
                for _, kind, (a, b, c, d) in plan.boxes
                if kind == CUT and x - 120 <= a < c <= x + BAY + 120 and b <= START and d >= TURN
            )
            if (
                left[0] != wall_x[0][1]
                or right[1] != wall_x[1][0]
                or right[0] - left[1] != WELL
                or max(b for a, b, c in treads) != TURN
            ):
                self.flag("stair-wall-or-well", x, left, right, wall_x)
            door = [
                (a, b, r)
                for _, kind, (a, b, r, _, _) in plan.arcs
                if kind == OPEN and x < a < x + BAY and b == C2 + 120
            ]
            if len(door) != 2:
                self.flag("stair-door", x, door)
            for a, b, r in door:
                self.gap("open-stair-door-to-first-tread", min(t[1] for t in treads) - b - r)
        hatch = [box for _, kind, box in views["roof"].boxes if kind == EDGE and box == HATCH]
        detail_hatch = [
            (a - 15200, b + C2, c - 15200, d + C2) for _, kind, (a, b, c, d) in detail.boxes if kind == EDGE
        ]
        if not hatch or detail_hatch != hatch or HATCH[3] >= START:
            self.flag("hatch-to-top-landing", hatch, detail_hatch)
        self.checks["stair cores"] += 2

    def section(self, p, views):
        arrows = [
            (a, c)
            for _, kind, (a, b), (c, d) in views["plan"].lines
            if kind == CUT and b == d and (b < 0 or b > DEPTH)
        ]
        if len(arrows) != 2 or any(a != 1800 or c <= a for a, c in arrows):
            self.flag("cut-looks-away-from-return", arrows)
        for _, layer, (x, y), (u, v) in views["plan"].lines:
            if layer == CUT and min(x, u) < 1800 < max(x, u):
                self.flag("cut-crosses-unexpected-wall", x, y, u, v)
        # Convert to physical distances from the south wall before testing visibility.
        sec = views["section"]
        south_on_right = any(kind == OPEN and a == DEPTH and b == p.sill for _, kind, (a, b), _ in sec.lines)

        def physical(x):
            return DEPTH - x if south_on_right else x

        lines = [(i, kind, (physical(a), b), (physical(c), d)) for i, kind, (a, b), (c, d) in sec.lines]
        if not south_on_right:
            self.flag("section-should-face-east")
        risers = [
            (a, b, d)
            for _, kind, (a, b), (c, d) in lines
            if kind == CUT and a == c and START <= a <= TURN and abs(d - b - p.rise) < EPS
        ]
        expected = [
            (START + i * TREAD, level * p.storey + i * p.rise, level * p.storey + (i + 1) * p.rise)
            for level in range(p.levels - 1)
            for i in range(STEPS)
        ]
        if sorted(risers) != sorted(expected):
            self.flag("cut-risers", len(risers))
        glass = [
            (a, b, d) for _, kind, (a, b), (c, d) in lines if kind == OPEN and a == c and d - b == p.glass
        ]
        expected = [
            (x, level * p.storey + p.sill, level * p.storey + p.sill + p.glass)
            for level in range(p.levels)
            for x in (0, 80, 160, WALL)
        ]
        expected.extend(
            (
                x,
                level * p.storey + p.storey // 2 + p.sill,
                level * p.storey + p.storey // 2 + p.sill + p.glass,
            )
            for level in range(p.levels - 1)
            for x in (REAR, REAR + 80, REAR + 160, DEPTH)
        )
        if sorted(glass) != sorted(expected):
            self.flag("section-window-registration", len(glass))
        for i, kind, (x, y), (u, v) in lines:
            if kind != EDGE or x == u or min(x, u) < START - EPS or max(x, u) > TURN + EPS:
                continue
            if x > u:
                x, u, y, v = u, x, v, y
            # Intersect each rear stroke with the filled, stepped foreground profile.
            m = (v - y) / (u - x)
            if m > EPS:
                continue
            for j, other_kind, (a, b), (c, d) in lines:
                if other_kind != CUT or b != d or abs(c - a - TREAD) > EPS or not START <= a < c <= TURN:
                    continue
                lo, hi = max(x, a), min(u, c)
                if lo >= hi - EPS:
                    continue
                z = (b - p.rise) // p.storey * p.storey
                soffit = z - p.slab + (x - START) * p.rise / TREAD
                if m < 0:
                    lo = max(lo, x + (b - y) / m)
                elif y >= b - EPS:
                    continue
                hi = min(hi, x + (y - soffit) / (p.rise / TREAD - m))
                if hi > lo + EPS:
                    self.flag("hidden-return-through-cut", i, j, [round(lo, 3), round(hi, 3)], b)
        # Parallel ink drawn on top of cut risers or across a landing junction.
        for a, b, d in risers:
            for i, kind, (x, y), (u, v) in lines:
                if kind == EDGE and x == u == a and min(d, max(y, v)) - max(b, min(y, v)) > EPS:
                    self.flag("post-on-riser", i, a, b, d)
        self.checks["cut risers"] += len(risers)

    def edits(self, sheets, views):
        # Check the stock ceiling and panel lines at both signed offsets,
        # including the local side of a conflict. Endpoints must stay supported.
        for key, sheet in sheets.items():
            model, edit = views[key], sheet.edit
            x, y, _ = edit["start"]
            u, v, _ = edit["end"]
            dx, dy, _ = edit["delta"]
            require(x != u and y == v and not dx and dy, "Expected a horizontal edit line")
            sides = [(a, min(b, d), max(b, d)) for _, _, (a, b), (c, d) in model.lines if a == c]
            for direction in (0, 1, -1):
                self.checks["edit line positions"] += 1
                h = y + direction * dy
                for endpoint in (x, u):
                    if not any(a == endpoint and b < h < d for a, b, d in sides):
                        self.flag("unsupported-joint", key, endpoint, h)
                for t in model.labels.values():
                    if line_in_box((x, h), (u, h), txt_box(t)):
                        self.flag("joint-over-label", key, h, t[1])
                for i, _, (a, b), (c, d) in model.lines:
                    if (
                        i != edit["index"]
                        and b == d == h
                        and min(max(a, c), max(x, u)) > max(min(a, c), min(x, u))
                    ):
                        self.flag("joint-on-line", key, h, i)
        stair, roof = sheets["stair"].edit, sheets["roof"].edit
        for endpoint in ("start", "end"):
            x, y, _ = stair[endpoint]
            u, v, _ = roof[endpoint]
            if x - 15200 != u or y + C2 != v or stair["delta"][1] != -roof["delta"][1]:
                self.flag("hatch-edit-mismatch", endpoint)
        ceiling = sheets["section"].edit
        section = sheets["section"]
        a, b = C1 + WALL // 2, C2 - WALL // 2
        expected = [(a, i * section.p.storey + 2700, b) for i in range(section.p.levels)]
        actual = sorted(
            (min(DEPTH - x, DEPTH - u), y, max(DEPTH - x, DEPTH - u))
            for _, kind, (x, y), (u, v) in views["section"].lines if kind == ITEM and y == v
        )
        if actual != expected or ceiling["start"][1] != 2700:
            self.flag("corridor-ceilings", actual)
        for _, height, _ in expected:
            z = height - 2700
            shifts = (-abs(ceiling["delta"][1]), 0, abs(ceiling["delta"][1])) if z == 0 else (0,)
            for shift in shifts:
                self.gap("ceiling-above-door", height + shift - (z + 2100))
                self.gap("ceiling-below-beam", z + section.p.storey - 480 - (height + shift))

    def run(self, cases=None):
        if cases is None:
            cases = product(WINDOW_WIDTHS, STOREY_HEIGHTS, SETBACKS)
        for n, values in enumerate(cases):
            self.case = values
            p = Params(*values)
            sheets = layouts(p)
            views = {key: Model(sheet) for key, sheet in sheets.items()}
            self.checks["sets"] += 1
            for k, name in enumerate(ORDER):
                self.checks["sheets"] += 1
                tag = f"g{5 * n + k:04d}"
                ordinals = None
                if isinstance(self.measured, HostBounds):
                    ordinals = self.measured.match(sheets[name], k, views[name], tag)
                self.labels(views[name], name, tag, ordinals)
            self.doors(views["plan"], "plan")
            self.doors(views["stair"], "stair")
            self.openings(p, sheets, views)
            self.rooms(p, views)
            self.stairs(p, views)
            self.section(p, views)
            self.edits(sheets, views)
        require(not self.measured, "Unmatched text measurements")
        for row in self.findings.values():
            row["cases"] = len(row["cases"])
        return dict(
            textSource="AutoCAD GeometricExtents"
            if self.measured is not None
            else "fixture txt.shx estimate",
            checked=self.checks,
            minimumGapsMm=self.minimum,
            findings=self.findings,
        )


def main():
    ap = argparse.ArgumentParser(description=__doc__)
    ap.add_argument("--bounds", type=Path)
    ap.add_argument("--samples", action="store_true", help="Use only the default and variant pair")
    ap.add_argument("--out", type=Path)
    args = ap.parse_args()
    report = Audit(bounds_file(args.bounds) if args.bounds else None).run(SAMPLES if args.samples else None)
    if args.out:
        with args.out.open("x", encoding="utf-8") as fp:
            json.dump(report, fp, indent=2)
    print(report["textSource"], dict(report["checked"]), report["minimumGapsMm"])
    for key, row in report["findings"].items():
        print(key, row["cases"], "sets", row["events"], "events", row["examples"][0])
    return int(bool(report["findings"]))


if __name__ == "__main__":
    raise SystemExit(main())
