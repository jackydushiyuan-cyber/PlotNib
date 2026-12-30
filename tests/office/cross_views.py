"""Independent, offline cross-view review of the anonymous five-sheet fixture.

The optional --reopen path refers to the local output of packed_host.py --reopen.
Only actual entget return values are parsed. No CAD command is executed here.
"""

from __future__ import annotations

import argparse
from collections import defaultdict
from copy import deepcopy
from dataclasses import dataclass, field
from hashlib import sha256
from itertools import product
import json
from math import isclose, pi
from pathlib import Path
import re
import sys

VIEWS = ("plan", "section", "front", "stair", "roof")
CUT, OPEN, EDGE, ITEM = "A-CUT", "A-OPEN", "A-EDGE", "A-ITEM"


class Mismatch(ValueError):
    def __init__(self, name, evidence):
        self.name = name
        super().__init__(f"{name}: {evidence}")


def check(condition, name, evidence):
    if not condition:
        raise Mismatch(name, evidence)


def single(rows, name):
    rows = list(rows)
    check(len(rows) == 1, name, f"expected one match, found {len(rows)}")
    return rows[0]


def xy(p):
    return tuple(p[:2])


def rectangle(item):
    pts = [xy(p) for k, p in item if k == 10]
    (x, y), b, (u, v), d = pts
    check(x < u and y < v and b == (u, y) and d == (x, v), "RECTANGLE", pts)
    return x, y, u, v


def wall_sections(lines):
    """Recover solid cells from actual trimmed faces by even/odd scan conversion."""
    # Separate detached section markers. Each shaft ends at two oblique heads.
    strokes = [t[1:] for t in lines if t[0] == CUT]
    tips = {(max(x, u), v if x < u else y) for x, y, u, v in strokes if x != u and y != v}
    tails = {(min(x, u), y) for x, y, u, v in strokes if y == v and (max(x, u), y) in tips}
    joins, faces = defaultdict(list), []
    for x, y, u, v in strokes:
        if x != u and y != v:
            continue
        if any((y == v == level and min(x, u) == base) or
               (x == u == base and min(y, v) < level < max(y, v)) for base, level in tails):
            continue
        for point in ((x, y), (u, v)):
            joins[point].append(x == u)
        if x == u:
            faces.append((x, min(y, v), max(y, v)))
    for point, incidents in joins.items():
        check(sorted(incidents) == [False, True], "OPEN-WALL-JOINT", point)
    levels = sorted({y for _, y in joins})
    rows = []
    for lo, hi in zip(levels, levels[1:]):
        cuts = sorted(x for x, y, v in faces if y <= lo and hi <= v)
        check(len(cuts) % 2 == 0 and len(set(cuts)) == len(cuts), "WALL-CROSSING", (lo, cuts))
        rows.append(set(zip(cuts[::2], cuts[1::2])))
    rects, active = [], {}
    for i, spans in enumerate(rows):
        # Retain the width of through-walls at T junctions. A reveal is measured
        # from its inner face rather than through the perpendicular wall.
        continuous = rows[i-1] & rows[i+1] if 0 < i < len(rows) - 1 else set()
        following = {}
        for a, b in sorted(spans):
            stations = sorted({a, b} | {x for pair in continuous for x in pair if a < x < b})
            for x, u in zip(stations, stations[1:]):
                index = active.get((x, u))
                if index is None:
                    index = len(rects)
                    rects.append((CUT, x, levels[i], u, levels[i+1]))
                else:
                    rects[index] = (*rects[index][:4], levels[i+1])
                following[x, u] = index
        active = following
    return rects


def projected(items, blocks):
    """Unpack door and outlet geometry by type; keep windows as measurable symbols."""
    for item in items:
        t = dict(item)
        if t[0] == "INSERT":
            check([t[c] for c in (41, 42, 43, 50)] == [1, 1, 1, 0], "BLOCK-TRANSFORM", t[10])
            members = blocks[t[2]]
            kinds = [dict(m)[0] for m in members]
            if "ARC" in kinds or "CIRCLE" in kinds:
                x, y = xy(t[10])
                check(t[8] == OPEN and all(k in ("LINE", "CIRCLE", "ARC") for k in kinds),
                      "UNEXPECTED-SYMBOL", t[2])
                for member in members:
                    yield [(k, (x + v[0], y + v[1]) if k in (10, 11) else OPEN if k == 8 else v)
                           for k, v in member]
                continue
        yield item


@dataclass
class Scene:
    # Simple model-space geometry. Do not import generator dimensions, edit
    # anchors, window schedules or shared geometry-audit helpers.
    lines: list = field(default_factory=list)
    boxes: list = field(default_factory=list)
    arcs: list = field(default_factory=list)
    windows: list = field(default_factory=list)
    outlets: list = field(default_factory=list)
    labels: list = field(default_factory=list)

    @classmethod
    def read(cls, items, blocks):
        result = cls()
        for item in projected(items, blocks):
            t = dict(item)
            k, layer = t[0], t[8]
            if k == "LINE":
                result.lines.append((layer, *xy(t[10]), *xy(t[11])))
            elif k == "LWPOLYLINE":
                result.boxes.append((layer, *rectangle(item)))
            elif k == "ARC" and layer == OPEN:
                angles = tuple(round(t[c] / (pi / 2)) % 4 for c in (50, 51))
                check(
                    (angles[1] - angles[0]) % 4 == 1
                    and all(abs(t[c] / (pi / 2) - round(t[c] / (pi / 2))) < 1e-4 for c in (50, 51)),
                    "DOOR-SWING",
                    t[10],
                )
                result.arcs.append((*xy(t[10]), t[40], angles[0]))
            elif k == "INSERT":
                x, y = xy(t[10])
                pts = [xy(p) for member in blocks[t[2]] for c, p in member if c in (10, 11)]
                xs, ys = zip(*pts)
                result.windows.append((x + min(xs), y + min(ys), x + max(xs), y + max(ys)))
            elif k == "CIRCLE" and layer == OPEN:
                result.outlets.append((*xy(t[10]), t[40]))
            elif k == "TEXT":
                result.labels.append((t[1], *xy(t[11])))
        if result.arcs and not any(layer == CUT for layer, *_ in result.boxes):
            result.boxes.extend(wall_sections(result.lines))
        return result

    def double_doors(self, south=False):
        # Match by actual quarter-arcs, common meeting point and both drawn leaves.
        pairs = []
        left, right, sign = (3, 2, -1) if south else (0, 1, 1)
        for x, y, r, q in self.arcs:
            if q == left and (x + 2 * r, y, r, right) in self.arcs:
                for a in (x, x + 2 * r):
                    check((OPEN, a, y, a, y + sign * r) in self.lines, "DOOR-LEAF", (a, y))
                pairs.append((x, x + 2 * r, y))
        return sorted(pairs)


# Read the fixed numeric and quoted DXF groups actually printed by ENTGET.
# Ignore commands, checkrec expectations, entity pointers and any other output.
GROUP = re.compile(r'\((\d+) (?:\. ("[^"]*"|[-+0-9.eE]+)|([-+0-9.eE]+(?: [-+0-9.eE]+){1,2}))\)')


def native(root, case):
    check((root / "seed.marker").read_bytes() == b"office-draft-test/1", "HOST", "wrong fixture")
    manifest = json.loads((root / (case + ".json")).read_bytes())
    scenes = {}
    for key in VIEWS:
        name = key + ".dwg"
        stage = root / "reopen" / case / key
        entry = single((r for r in manifest["Sheets"] if r["File"] == name), "HOST")
        for path in (root / case / name, stage / "copy.dwg"):
            check(sha256(path.read_bytes()).hexdigest() == entry["Sha256"], "HOST-HASH", (case, key))
        raw = (stage / "read.log").read_bytes()
        log = raw.decode("utf-16-le" if b"\0" in raw[:128] else "mbcs" if sys.platform == "win32" else "latin1")
        check("\nOFFICE_VERIFIED" in log and "\nOFFICE_MISMATCH" not in log, "HOST-READ", (case, key))
        model, blocks, current = [], {}, None
        for line in log.splitlines():
            if line.startswith("OFFICE_BLOCK "):
                # accoreconsole echoes the string returned by (princ ...) on the same line.
                current = line.split('"', 1)[0].split()[1]
                check(current not in blocks, "HOST-DUPLICATE-BLOCK", current)
                blocks[current] = []
                continue
            if not line.startswith("((-1 . <"):
                continue
            item = []
            for code, atom, vector in GROUP.findall(line):
                value = (
                    tuple(map(float, vector.split()))
                    if vector
                    else (atom[1:-1] if atom.startswith('"') else float(atom))
                )
                item.append((int(code), value))
            (blocks.setdefault(current, []) if dict(item)[8] == "0" else model).append(item)
        handles = json.loads((root / (case + "-" + name + ".json")).read_bytes())
        check(
            [dict(item)[5] for item in model] == handles and len(model) == entry["EntityCount"],
            "HOST-HANDLES",
            (case, key, len(model)),
        )
        names = {dict(item)[2] for item in model if dict(item)[0] == "INSERT"}
        if set(blocks) == {None} and len(names) == 1:  # Legacy one-definition log.
            blocks[next(iter(names))] = blocks.pop(None)
        check(names == set(blocks) and all(blocks.values()), "HOST-BLOCK", (case, key))
        scenes[key] = Scene.read(model, blocks)
    return scenes


def outline(plan, section):
    walls = [b[1:] for b in plan.boxes if b[0] == CUT]
    border = min(b[0] for b in walls), min(b[1] for b in walls), max(b[2] for b in walls), max(b[3] for b in walls)
    depth = border[3] - border[1]
    floors = sorted(
        (v, y) for layer, x, y, u, v in section.boxes if layer == CUT and u == depth and u - x > depth / 2
    )
    check(len(floors) == 6 and floors[0][0] == 0, "SLAB-LEVELS", floors)
    return border, floors


def stair_geometry(view, door):
    a, b, hinge = door
    centre = (a + b) / 2
    groups = defaultdict(list)
    for layer, x, y, u, v in view.lines:
        if layer == EDGE and y == v and y > hinge and u - x > b - a and abs((x + u) / 2 - centre) < 2 * (b - a):
            groups[x, u].append(y)
    check(len(groups) == 2, "STAIR-RUNS", groups)
    (x, u), (w, right) = sorted(groups)
    run = sorted(groups[w, right])
    left = sorted(groups[x, u])
    check(
        len(run) >= 3 and left in (run, run[: len(run) // 2] + run[len(run) // 2 + 1 :]), "STAIR-TREADS", (left, run)
    )
    going = run[1] - run[0]
    check(all(e - d == going > 0 for d, e in zip(run, run[1:])), "STAIR-GOING", run)
    check(u - x == right - w and u < centre < w and (u + w) / 2 == centre, "STAIR-WELL", (x, u, w, right))
    for a0 in (x, right):
        check(
            any(
                layer == CUT and a0 in (x0, x1) and y0 <= run[0] < run[-1] <= y1
                for layer, x0, y0, x1, y1 in view.boxes
            ),
            "STAIR-WALL",
            a0,
        )
    if view.windows:
        rear = single((t for t in view.windows if t[1] > run[-1] and (t[0] + t[2]) / 2 == centre), "STAIR-WINDOW")
    else:
        panes = sorted(
            (a0, y, c0)
            for layer, a0, y, c0, d0 in view.lines
            if layer == OPEN and y == d0 and y > run[-1] and (a0 + c0) / 2 == centre
        )
        check(len(panes) == 4, "STAIR-WINDOW", panes)
        rear = panes[0][0], panes[0][1], panes[-1][2], panes[-1][1]
    check(run[0] - hinge == rear[1] - run[-1] == u - x, "STAIR-LANDINGS", (hinge, run[0], run[-1], rear))
    return (
        b - a,
        u - x,
        w - u,
        going,
        tuple(y - hinge for y in run),
        (rear[0] - centre, rear[1] - hinge, rear[2] - centre, rear[3] - hinge),
    )


def stairs(views, border, floors):
    plan, detail, sec = views["plan"], views["stair"], views["section"]
    cores, doors = plan.double_doors(), detail.double_doors()
    check(len(cores) == 2 and len(doors) == 3, "STAIR-DOORS", (cores, doors))
    west = cores[0]
    base = stair_geometry(plan, west)
    for view, door in [(plan, cores[1])] + [(detail, d) for d in doors]:
        check(stair_geometry(view, door) == base, "STAIR-REGISTRATION", door)
    # Plan y increases northwards. In the east-facing section north is left.
    depth = border[3] - border[1]
    stations = [y + west[2] for y in base[4]]
    profiles = [
        (depth - x, y, v) for layer, x, y, u, v in sec.lines if layer == CUT and x == u and 0 < x < depth and y >= 0
    ]
    check(len(profiles) == len(stations) * (len(floors) - 2), "STAIR-RISERS", len(profiles))
    for (z, _), (top, _) in zip(floors[:-2], floors[1:-1]):
        mid = (z + top) / 2
        flight = sorted(t for t in profiles if z <= t[1] < mid)
        check([r[0] for r in flight] == stations, "STAIR-PROFILE", (stations, flight))
        rise = (mid - z) / len(flight)
        for i, (_, lo, hi) in enumerate(flight):
            check((lo, hi) == (z + i * rise, z + (i + 1) * rise), "STAIR-RISE", (lo, hi, rise))
        # The final return riser coincides with the slab edge in projection.
        # The eleven visible verticals must rise in the opposite direction.
        for i, station in enumerate(reversed(stations[1:])):
            x = depth - station
            check((EDGE, x, mid + i * rise, x, mid + (i + 1) * rise) in sec.lines, "STAIR-RETURN", (top, station))
        check(
            any(
                layer == CUT and x == depth - stations[0] and u == depth and y < top == v
                for layer, x, y, u, v in sec.boxes
            ),
            "STAIR-ARRIVAL",
            top,
        )
        rear = base[5][1] + west[2]
        check((CUT, depth - stations[-1], mid, depth - rear, mid) in sec.lines, "STAIR-HALF-LANDING", mid)
    return (
        west,
        doors[-1],
        stations[0],
        dict(
            width=base[1],
            well=base[2],
            going=base[3],
            risersPerRun=len(stations),
            rise=(floors[1][0] - floors[0][0]) / (2 * len(stations)),
        ),
    )


def cut(views, west, flight, border, floors):
    """Determine the cut in plan, then compare actual projected openings."""
    plan, front, sec = views["plan"], views["front"], views["section"]
    depth = border[3]
    arrows = sorted((y, x, u) for layer, x, y, u, v in plan.lines
                    if layer == CUT and y == v and (y < border[1] or y > depth))
    check(
        len(arrows) == 2
        and arrows[0][0] < 0 < depth < arrows[1][0]
        and arrows[0][1:] == arrows[1][1:]
        and arrows[0][1] < arrows[0][2],
        "SECTION-DIRECTION",
        arrows,
    )
    axis = arrows[0][1]
    rail = sum(west[:2]) / 2 - flight["well"] / 2
    check(rail - flight["width"] < axis < rail and west[0] < axis < west[1], "SECTION-STAIR", axis)
    south, rear = sorted(t for t in plan.windows if t[0] < axis < t[2])
    check(south[1] == 0 and rear[3] == depth and south[3] == depth - rear[1], "SECTION-SIDES", (south, rear))
    # Locate actual jamb pairs cut through the office and stair doors.
    office = single(((x, x + r, y) for x, y, r, q in plan.arcs if q == 3 and x < axis < x + r), "SECTION-OFFICE")
    lintels = []
    for a, b, hinge in (office, west):
        left = single(
            ((y, v) for layer, x, y, u, v in plan.boxes if layer == CUT and u == a and hinge in (y, v)),
            "SECTION-JAMB",
        )
        check(
            any(layer == CUT and x == b and (y, v) == left for layer, x, y, u, v in plan.boxes), "SECTION-JAMB", left
        )
        centre = depth - sum(left) / 2
        panels = sorted((y, v) for layer, x, y, u, v in sec.boxes if layer == OPEN and (x + u) / 2 == centre)
        check([y for y, _ in panels] == [z for z, _ in floors[:-1]], "SECTION-DOOR", panels)
        lintels.append((depth - left[1], depth - left[0], panels))
        for (_, head), (_, soffit) in zip(panels, floors[1:]):
            check((CUT, depth - left[1], head, depth - left[0], soffit) in sec.boxes, "SECTION-HEAD", (centre, head))
    # Only permanent interior fittings appear here. Establish clear span from
    # the two actual wall faces, and read beam undersides from their strokes.
    north, south_wall = sorted(lintels)
    span = north[1], south_wall[0]
    ceilings = sorted((y, v, min(x, u), max(x, u)) for layer, x, y, u, v in sec.lines if layer == ITEM)
    check(len(ceilings) == len(floors) - 1, "CEILING-COUNT", ceilings)
    for i, (y, v, a, b) in enumerate(ceilings):
        z, top = floors[i][0], floors[i + 1][0]
        check((a, b) == span and a < b and y == v, "CEILING-SPAN", (i, a, b, span))
        for x, u, doors in lintels:
            beam = single(
                (p for kind, l, p, r, q in sec.lines
                 if kind == EDGE and p == q and (min(l, r), max(l, r)) == (x, u) and z < p < top),
                "CEILING-BEAM",
            )
            check(doors[i][1] < y, "CEILING-DOOR", (i, doors[i], y))
            check(y < beam < floors[i + 1][1], "CEILING-SOFFIT", (i, y, beam))
    ceiling_heights = [y - floor[0] for (y, *_), floor in zip(ceilings, floors)]
    check(len(set(ceiling_heights)) == 1, "CEILING-LEVEL", ceiling_heights)
    # Compare all sill/head heights with the four strokes in section. North
    # windows light half-landings, hence there is one fewer than in the south.
    sill, head = single(
        ((y, v) for x, y, u, v in front.windows if x < axis < u and 0 < y < v < floors[1][1]), "SECTION-SILL"
    )
    levels = [z for z, _ in floors[:-1]]
    check(
        all((y, v) in [(z + sill, z + head) for z in levels] for _, y, _, v in front.windows),
        "SECTION-ELEVATION",
        (sill, head),
    )
    expected = []
    for t, heights in [(south, levels), (rear, [(a + b) / 2 for a, b in zip(levels, levels[1:])])]:
        for z in heights:
            for i in range(4):
                x = depth - t[1] - i * (t[3] - t[1]) / 3
                expected.append((x, z + sill, x, z + head))
    actual = [t[1:] for t in sec.lines if t[0] == OPEN]
    check(sorted(actual) == sorted(expected), "SECTION-WINDOWS", set(actual) ^ set(expected))
    return dict(axisX=axis, sill=sill, head=head, corridorWidth=span[1] - span[0], ceilingHeight=ceiling_heights[0])


def hatch(views, west, top, start):
    dx, dy = west[0] - top[0], west[2] - top[2]
    stair, roof = views["stair"], views["roof"]
    slot = single(((x + dx, y + dy, u + dx, v + dy) for layer, x, y, u, v in stair.boxes if layer == EDGE), "HATCH")
    check((EDGE, *slot) in roof.boxes, "HATCH-POSITION", slot)
    x, y, u, v = slot
    check(west[1] < x < u and west[2] < y < v < start, "HATCH-LANDING", slot)
    seam = single(
        ((a + dx, b + dy, c + dx, d + dy) for layer, a, b, c, d in stair.lines if layer == ITEM), "HATCH-SEAM"
    )
    check(
        (ITEM, *seam) in roof.lines and seam[0] == x and seam[2] == u and y < seam[1] == seam[3] < v,
        "HATCH-SEAM",
        seam,
    )
    return slot


def drainage(views, border, floors):
    roof, front, sec = views["roof"], views["front"], views["section"]
    check((CUT, *border) in roof.boxes, "ROOF-FOOTPRINT", border)
    left, _, right, depth = border
    top = floors[-1][0]
    check((EDGE, left, top, right, top) in front.lines, "ROOF-SLAB", top)
    high = single(
        (y for layer, x, y, u, v in front.lines if layer == CUT and y == v and (x, u) == (left, right)), "PARAPET"
    )
    caps = [v for layer, x, y, u, v in sec.boxes if layer == CUT and y == top]
    check(caps == [high, high] and high > top, "PARAPET", (high, caps))
    caption = single((t for t, _, _ in roof.labels if t.startswith("SLAB ")), "ROOF-LEVEL-NOTE")
    note = re.search(r"SLAB \+(\d+) +/ +PARAPET \+(\d+)", caption)
    check(note is not None and tuple(map(int, note.groups())) == (top, high), "ROOF-LEVEL-NOTE", caption)
    # Measure both graded runs from their real section endpoints, then map
    # the gutter/ridge stations to the roof plan and compare ALL six arrows.
    north = depth
    axes = sorted(y for layer, x, y, u, v in roof.lines if layer == EDGE and y == v and u - x > (right - left) / 2)
    check(len(axes) == 3, "ROOF-AXES", axes)
    slopes = sorted(
        (min(north - x, north - u), max(north - x, north - u), 100 * (v - y) / (x - u))
        for layer, x, y, u, v in sec.lines
        if layer == EDGE and x != u and y != v and min(y, v) > top
    )
    check([(a, b) for a, b, _ in slopes] == list(zip(axes, axes[1:])), "ROOF-GUTTERS", (axes, slopes))
    labels = [(float(t[:-1]), y) for t, _, y in roof.labels if t.endswith("%")]
    for a, b, percent in slopes:
        marked = [n for n, y in labels if a < y < b]
        arrows = [
            (y, v)
            for layer, x, y, u, v in roof.lines
            if layer == "A-NOTE" and x == u and a < min(y, v) < max(y, v) < b
        ]
        check(
            (percent > 0) == (a == axes[0]) and len(marked) == 3 and all(isclose(n, abs(percent)) for n in marked),
            "ROOF-SLOPE",
            (percent, marked),
        )
        check(len(arrows) == 3 and all((v - y) * percent < 0 for y, v in arrows), "ROOF-DIRECTION", arrows)
    pipes = sorted(x for layer, x, y, u, v in front.lines if layer == EDGE and x == u and 0 < y < v == top)
    check(len(pipes) == 8, "ROOF-PIPE-LINES", pipes)
    centres = [(x + u) / 2 for x, u in zip(pipes[::2], pipes[1::2])]
    south = sorted(x for x, y, r in roof.outlets if y + r < axes[0])
    rear = sorted(x for x, y, r in roof.outlets if y - r > axes[-1])
    check(south == centres == rear, "ROOF-PIPE-CENTRES", (south, centres, rear))
    return dict(roof=top, parapet=high, percent=[r[2] for r in slopes], pipeX=centres)


def lobby(views, border, floors):
    plan, front, sec = views["plan"], views["front"], views["section"]
    left, right, base = single(plan.double_doors(True), "LOBBY-DOOR")
    centre = (left + right) / 2
    jambs = [(x, u) for layer, x, y, u, v in plan.boxes if layer == CUT and y == base]
    check(
        (
            any(u == left for _, u in jambs)
            and any(x == right for x, _ in jambs)
            and not any(max(x, left) < min(u, right) for x, u in jambs)
        ),
        "LOBBY-OPENING",
        (jambs, left, right),
    )
    entry = single((b[1:] for b in front.boxes if b[0] == OPEN), "LOBBY-FRAME")
    check(entry[:3] == (left, 0, right), "LOBBY-FRAME", (entry, left, right))
    rail = single(
        (y for layer, x, y, u, v in front.lines if layer == OPEN and y == v and (x, u) == (left, right)),
        "LOBBY-TRANSOM",
    )
    check(0 < rail < entry[3] and (OPEN, centre, 0, centre, rail) in front.lines, "LOBBY-LEAVES", centre)
    # Recess aligns to the two side walls and the first elevated slab soffit.
    reveal = min(a for a, _ in jambs), max(b for _, b in jambs)
    check(
        base > 0 and (EDGE, reveal[0], floors[1][1], reveal[1], floors[1][1]) in front.lines, "LOBBY-RECESS", reveal
    )
    south = sorted((x, u) for x, y, u, v in plan.windows if y in (0, base))
    recessed = sorted((x, u) for x, y, u, v in plan.windows if y == base)
    check(
        len(south) == 6
        and len(recessed) == 2
        and recessed == [s for s in south if reveal[0] < s[0] < s[1] < reveal[1]]
        and recessed[0][1] < left < right < recessed[1][0],
        "LOBBY-WINDOWS",
        recessed,
    )
    by_sill = defaultdict(list)
    for x, y, u, v in front.windows:
        by_sill[y].append((x, u))
    check(
        len(by_sill) == len(floors) - 1 and all(sorted(row) == south for row in by_sill.values()),
        "LOBBY-ELEVATION-WINDOWS",
        south,
    )
    outside = single((y for layer, x, y, u, v in front.lines if layer == CUT and y == v < 0), "LOBBY-GRADE")
    check(
        [y for layer, x, y, u, v in sec.lines if layer == CUT and y == v < 0] == [outside, outside],
        "LOBBY-GRADE",
        outside,
    )
    feet = sorted((x, v) for layer, x, y, u, v in plan.lines if layer == EDGE and x == u and y == base and v < y)
    check(len(feet) == 2 and feet[0][1] == feet[1][1], "LOBBY-PLATFORM", feet)
    a, b = feet[0][0], feet[1][0]
    noses = sorted(y for layer, x, y, u, v in plan.lines if layer == EDGE and y == v and (x, u) == (a, b))
    heights = sorted(
        [outside] + [y for layer, x, y, u, v in front.lines if layer == EDGE and y == v and (x, u) == (a, b)] + [0]
    )
    check(
        a < left
        and b > right
        and (a + b) / 2 == centre
        and (EDGE, a, 0, left, 0) in front.lines
        and (EDGE, right, 0, b, 0) in front.lines
        and len(noses) == len(heights) - 1 >= 2
        and noses[0] == feet[0][1]
        and len({v - y for y, v in zip(noses, noses[1:])}) == len({v - y for y, v in zip(heights, heights[1:])}) == 1,
        "LOBBY-STEPS",
        (feet, noses, heights),
    )
    return dict(
        width=right - left,
        leaf=(right - left) / 2,
        setback=base,
        platformWidth=b - a,
        platformDepth=base - noses[-1],
        steps=len(noses),
        rise=heights[1] - outside,
    )


def review(views):
    border, floors = outline(views["plan"], views["section"])
    west, top, start, flight = stairs(views, border, floors)
    return dict(
        stairs=flight,
        cut=cut(views, west, flight, border, floors),
        hatch=hatch(views, west, top, start),
        roof=drainage(views, border, floors),
        entrance=lobby(views, border, floors),
    )


def faults(views):
    """Mutate exactly one primitive on one in-memory sheet per probe."""

    def change(name, target, collection, match, indices, offset):
        copy = deepcopy(views[target])
        rows = getattr(copy, collection)
        i = next(i for i, row in enumerate(rows) if match(*row))
        data = list(rows[i])
        for index in indices:
            data[index] += offset
        rows[i] = tuple(data)
        try:
            review({**views, target: copy})
        except Mismatch as err:
            check(err.name == name, "UNEXPECTED-DIAGNOSTIC", (name, str(err)))
            return name
        raise Mismatch("MISSED-DEFECT", name)

    return [
        change(
            "STAIR-PROFILE",
            "section",
            "lines",
            lambda layer, x, y, u, v: layer == CUT and x == u and y == 0,
            (1, 3),
            20,
        ),
        change(
            "STAIR-RETURN",
            "section",
            "lines",
            lambda layer, x, y, u, v: layer == EDGE and x == u and 0 < v - y < 200,
            (1, 3),
            20,
        ),
        change("SECTION-DIRECTION", "plan", "lines", lambda layer, x, y, u, v: layer == CUT and y == v < 0, (3,), -840),
        change("SECTION-WINDOWS", "section", "lines", lambda layer, x, y, u, v: layer == OPEN and x == u, (2, 4), 50),
        change("CEILING-SPAN", "section", "lines", lambda layer, *_: layer == ITEM, (1,), 120),
        change("CEILING-DOOR", "section", "lines", lambda layer, *_: layer == ITEM, (2, 4), -600),
        change("CEILING-SOFFIT", "section", "lines", lambda layer, *_: layer == ITEM, (2, 4), 700),
        change("CEILING-LEVEL", "section", "lines", lambda layer, *_: layer == ITEM, (2, 4), 30),
        change("HATCH-POSITION", "stair", "boxes", lambda layer, *_: layer == EDGE, (2, 4), 50),
        change("HATCH-SEAM", "roof", "lines", lambda layer, *_: layer == ITEM, (2, 4), 60),
        change(
            "ROOF-SLOPE",
            "section",
            "lines",
            lambda layer, x, y, u, v: layer == EDGE
            and y != v
            and x != u
            and min(y, v) > max(t[4] for t in views["section"].boxes if t[0] == CUT and t[3] - t[1] > 1000),
            (4,),
            20,
        ),
        change("ROOF-PIPE-CENTRES", "roof", "outlets", lambda *_: True, (0,), 100),
        change("LOBBY-LEAVES", "front", "lines", lambda layer, x, y, u, v: layer == OPEN and x == u, (1, 3), 90),
        change("LOBBY-STEPS", "plan", "lines", lambda layer, x, y, u, v: layer == EDGE and y == v < 100, (3,), -100),
    ]


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--reopen", type=Path, help="Also check anonymous packed_host --reopen returns")
    args = parser.parse_args()
    sys.path.insert(0, str(Path(__file__).resolve().parent))
    from layouts import Params, layouts

    # Deliberately enumerate the published options on the review side.
    cases = 0
    for values in product(range(1500, 2101, 100), (3360, 3600, 3840), range(900, 1801, 100)):
        generated = layouts(Params(*values))
        scenes = {k: Scene.read(s.items, s.blocks) for k, s in generated.items()}
        try:
            metrics = review(scenes)
            if cases == 0:
                print("PASS injected defects", ", ".join(faults(scenes)))
        except Mismatch as err:
            raise SystemExit(f"Failed at {values}: {err}") from err
        cases += 1
    print(f"PASS {cases} in-memory sets across all five views")
    if args.reopen:
        for case in ("default", "variant"):
            scenes = native(args.reopen, case)
            metrics = review(scenes)
            probes = faults(scenes)
            print(f"PASS {case} ENTGET with {len(probes)} injected defects detected", json.dumps(metrics))


if __name__ == "__main__":
    main()
