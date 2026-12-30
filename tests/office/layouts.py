"""Model-space geometry for the anonymous office integration fixture, in millimetres."""
from __future__ import annotations

from collections import Counter, defaultdict
from dataclasses import dataclass
import math


CUT, EDGE, OPEN, GRID, NOTE, ITEM = "A-CUT", "A-EDGE", "A-OPEN", "A-GRID", "A-NOTE", "A-ITEM"
# ACI colour and lineweight in hundredths of a millimetre.
LAYERS = {CUT: (7, 50), EDGE: (7, 25), OPEN: (4, 18), GRID: (8, 13), NOTE: (2, 18), ITEM: (3, 18)}
BAY, WALL = 4800, 240
HALF_WALL = WALL // 2
# Axes 1–7, A–D. All wall offsets reference these structural centre lines.
AXES_X = tuple(i * BAY for i in range(7))
AXES_Y = (HALF_WALL, 7800, 10200, 18000 - HALF_WALL)
WIDTH = AXES_X[-1] - AXES_X[0]
SOUTH, C1, C2, NORTH = AXES_Y
DEPTH = NORTH + HALF_WALL
REAR = NORTH - HALF_WALL
LANDING = 2180
START, TURN = C2 + WALL // 2 + LANDING, REAR - LANDING
TREAD, STEPS, WELL = 280, 12, 200
FLIGHT = (BAY - WALL - WELL) // 2
DRAINS = (600, 8400, 20400, 28200)
PIPE_RADIUS = 55
HATCH = (3400, 10800, 4300, 11700)
CENTRES = tuple((a + b) // 2 for a, b in zip(AXES_X, AXES_X[1:]))
WINDOW_WIDTHS = range(1500, 2101, 100)
STOREY_HEIGHTS = (3360, 3600, 3840)
SETBACKS = range(900, 1801, 100)
ENTRIES = (-1, 0, 1)
CANOPIES = (2900, 4200)


@dataclass(frozen=True)
class Params:
    window: int = 1800
    storey: int = 3600
    setback: int = 1500
    entry: int = 0
    canopy: int = 2900
    paired: bool = False
    sill = 900
    glass = 1800
    levels = 5
    parapet = 1200
    slab = 150
    exterior = -450

    def __post_init__(self):
        for value, choices in ((self.window, WINDOW_WIDTHS), (self.storey, STOREY_HEIGHTS),
                               (self.setback, SETBACKS), (self.entry, ENTRIES), (self.canopy, CANOPIES)):
            if type(value) is not int or value not in choices:
                raise ValueError("Parameter outside the tested office geometry")
        if type(self.paired) is not bool:
            raise ValueError("Expected a boolean for paired windows")

    @property
    def lobby_x(self):
        return AXES_X[3 + self.entry]

    @property
    def reveal(self):
        return AXES_X[2 + self.entry] + HALF_WALL, AXES_X[4 + self.entry] - HALF_WALL

    @property
    def drains(self):
        # A shifted recess would swallow one pipe. Keep its outlet over the
        # adjacent 240 mm return wall, with 65 mm either side of the pipe.
        left, right = self.reveal
        return tuple(WIDTH // 2 if left < x < right else x for x in DRAINS)

    @property
    def concept(self):
        if (self.entry, self.canopy, self.paired) == (0, 2900, False):
            return {}
        return dict(entry=self.entry, lobbyCenterX=self.lobby_x, canopyWidth=self.canopy,
                    pairedWindows=self.paired)

    @property
    def roof(self):
        return self.levels * self.storey

    @property
    def rise(self):
        return self.storey // (2 * STEPS)

    def describe(self):
        return dict(levels=self.levels, floorHeight=self.storey, roofLevel=self.roof,
                    floorLevels=[i * self.storey for i in range(self.levels)],
                    parapetHeight=self.parapet, exteriorLevel=self.exterior, slabDepth=self.slab,
                    widthBetweenEndAxes=WIDTH, outsideWidth=WIDTH + WALL, outsideDepth=DEPTH,
                    bayCenters=list(CENTRES), bayWidth=BAY, wallThickness=WALL,
                    corridorAxes=[C1, C2], lobbySetback=self.setback,
                    windowWidth=self.window, windowHeight=self.glass, sill=self.sill,
                    stair=dict(flightsPerStorey=2, risesPerFlight=STEPS, rise=self.rise, tread=TREAD,
                               run=TURN - START, well=WELL, flightWidth=FLIGHT, landingDepth=LANDING,
                               yStart=START, yTurn=TURN), roofHatch=list(HATCH),
                    southDrainX=list(self.drains), roofSlopePercent=2, **self.concept)


def pt(x, y):
    return x, y, 0


def segment(layer, x, y, u, v):
    if x == u and y == v:
        raise ValueError("Zero length line")
    return [(0, "LINE"), (8, layer), (10, pt(x, y)), (11, pt(u, v))]


def rectangle(layer, x, y, u, v):
    if not (x < u and y < v):
        raise ValueError((layer, x, y, u, v))
    return [(0, "LWPOLYLINE"), (100, "AcDbEntity"), (8, layer), (100, "AcDbPolyline"),
            (90, 4), (70, 1), (10, (x, y)), (10, (u, y)), (10, (u, v)), (10, (x, v))]


def symbol(p, plan):
    w, h = p.window, p.glass
    m = w // 2
    if plan:
        return [segment("0", 0, y, w, y) for y in (0, 80, 160, WALL)] + [segment("0", m, 0, m, WALL)]
    # Full-height paired edges and two interrupted transom lines. The measurable
    # division is the centre of the pair rather than either of its visible edges.
    out = [rectangle("0", 0, 0, w, h), rectangle("0", 60, 60, w - 60, h - 60)]
    out.extend(segment("0", x, 60, x, h - 60) for x in (m - 25, m + 25))
    for y in (1350, 1400):
        out.extend([segment("0", 60, y, m - 25, y), segment("0", m + 25, y, w - 60, y)])
    return out


class Sheet:
    def __init__(self, title, params, metrics):
        self.title, self.p, self.metrics = title, params, metrics
        self.items, self.windows = [], []
        self.dim_specs = []
        self.wall_footprints = []
        self.blocks = {}
        self.edit = None

    def line(self, layer, x, y, u, v):
        self.items.append(segment(layer, x, y, u, v))

    def path(self, layer, *points):
        for a, b in zip(points, points[1:]):
            self.line(layer, *a, *b)

    def box(self, layer, x, y, u, v):
        self.items.append(rectangle(layer, x, y, u, v))

    def circle(self, layer, x, y, radius):
        self.items.append([(0, "CIRCLE"), (8, layer), (10, pt(x, y)), (40, radius)])

    def arc(self, x, y, radius, start, end):
        self.items.append([(0, "ARC"), (8, OPEN), (10, pt(x, y)), (40, radius),
                           (50, math.radians(start % 360)), (51, math.radians(end % 360))])

    def label(self, x, y, text, h=245, vertical=False):
        self.items.append([(0, "TEXT"), (8, NOTE), (10, pt(x, y)), (40, h), (1, str(text)),
                           (50, math.pi / 2 if vertical else 0), (7, "Standard"),
                           (72, 1), (73, 2), (11, pt(x, y))])

    def marker(self, name, x, y, u, v, dx=0, dy=100):
        if self.edit is not None:
            raise ValueError("Only one edit target per sheet")
        self.edit = dict(index=len(self.items), role=name, type="LINE", layer=ITEM,
                         start=[x, y, 0], end=[u, v, 0], delta=[dx, dy, 0])
        self.line(ITEM, x, y, u, v)

    def window(self, center, y, plan):
        block = "C1" if plan else "C1_E"
        if block not in self.blocks:
            self.blocks[block] = symbol(self.p, plan)
        x = center - self.p.window // 2
        self.windows.append(dict(index=len(self.items), left=x, base=y, width=self.p.window,
                                 block=block, divisions=[0.5]))
        self.items.append([(0, "INSERT"), (8, OPEN), (2, block), (10, pt(x, y)),
                           (41, 1), (42, 1), (43, 1), (50, 0)])

    def arrow(self, x, y, u, v, size=160, layer=NOTE):
        self.line(layer, x, y, u, v)
        d = math.hypot(u - x, v - y)
        a, b = (u - x) / d * size, (v - y) / d * size
        for t in (-0.38, 0.38):
            self.line(layer, u, v, u - a - t * b, v - b + t * a)

    def dimensions(self, values, origin, row, vertical=False, h=215):
        # Keep the legacy preview and the native dimension recipe together.
        first = len(self.items)
        def xy(a, b):
            return (b, a) if vertical else (a, b)
        direction = 1 if row > origin else -1
        self.line(NOTE, *xy(values[0] - 60, row), *xy(values[-1] + 60, row))
        for x in values:
            self.line(NOTE, *xy(x, origin + direction * 120), *xy(x, row + direction * 100))
            self.line(NOTE, *xy(x - 70, row - 70), *xy(x + 70, row + 70))
        for x, u in zip(values, values[1:]):
            self.label(*xy((x + u) / 2, row + (-1 if vertical else 1) * (h / 2 + 95)), u - x, h, vertical)
        self.dim_specs.append((first, len(self.items), tuple(values), origin, row, vertical, h))

    def caption(self, x, y, subtitle):
        self.label(x, y, self.title, 390)
        self.line(EDGE, x - 4300, y - 370, x + 4300, y - 370)
        self.label(x, y - 720, subtitle + "   /   TEST MODEL   /   mm", 205)

    def layers(self):
        return sorted({dict(item)[8] for item in self.items})

    def describe(self, handles):
        def tag(entry):
            row = entry.copy()
            row["handle"] = handles[row.pop("index")]
            return row
        windows = [tag(w) for w in self.windows]
        return dict(title=self.title, parameters=self.metrics, edit=tag(self.edit), windows=windows,
                    firstHandle=windows[0]["handle"] if windows else None, layers=self.layers(),
                    modelCount=len(self.items), counts=dict(Counter(item[0][1] for item in self.items)))

    def check(self):
        if self.edit is None or self.items[self.edit["index"]][0][1] != "LINE":
            raise ValueError("Missing edit anchor")
        seen = set()
        for item in self.items:
            key = tuple(item)
            if item[0][1] == "LINE":
                key = ("LINE", *sorted([item[2][1], item[3][1]]))
            if key in seen:
                raise ValueError(f"Duplicate in {self.title}: {key}")
            seen.add(key)


class Walls:
    """Offset a centre line to two faces, split at openings, then trim contacts."""
    def __init__(self):
        self.rects = []

    def run(self, axis, start, end, openings=(), *, vertical=False):
        if start >= end:
            raise ValueError("Empty wall")
        lo, hi = axis - HALF_WALL, axis + HALF_WALL
        for x, width in [*sorted(openings), (end, 0)]:
            if x < start or x + width > end or width < 0:
                raise ValueError("Wall openings overlap")
            if x > start:
                self.rects.append((lo, start, hi, x) if vertical else (start, lo, x, hi))
            start = x + width

    def draw(self, sheet):
        # Adjacent wall cells share *parts* of an edge at L/T junctions.
        # Each endpoint flips edge visibility. Cancelling pairs at equal
        # stations removes internal seams and joins collinear outer runs.
        edges = defaultdict(Counter)
        for x, y, u, v in self.rects:
            for station in (x, u):
                edges[True, station].update((y, v))
            for station in (y, v):
                edges[False, station].update((x, u))
        for (vertical, station), counts in sorted(edges.items()):
            stops = sorted(x for x, n in counts.items() if n % 2)
            for a, b in zip(stops[::2], stops[1::2], strict=True):
                if vertical:
                    sheet.line(CUT, station, a, station, b)
                else:
                    sheet.line(CUT, a, station, b, station)
        # The audit uses these solid footprints for clearance checks only.
        sheet.wall_footprints.extend(self.rects)


def grid(s, detail_x=None):
    """Draw one continuous centre line per axis; keep bubbles clear of dimensions."""
    detail = detail_x is not None
    x0 = detail_x if detail else 0
    y0 = C2 if detail else 0
    x_axes = AXES_X[:2] if detail else AXES_X
    y_axes = AXES_Y[2:] if detail else AXES_Y
    r = 230 if detail else 280
    top = DEPTH - y0
    # The ground floor and roof carry their chains above the numbered heads.
    head = -760 if detail else top + 780
    start = top + 320 if detail else -360
    for n, station in enumerate(x_axes, 1):
        x = x0 + station
        s.line(GRID, x, start, x, head + (r if detail else -r))
        s.circle(GRID, x, head, r)
        s.label(x, head, n, 210 if detail else 245)
    end = x0 + x_axes[-1] + 790
    for name, station in zip("CD" if detail else "ABCD", y_axes, strict=True):
        y = station - y0
        s.line(GRID, x0 - 400, y, end - r, y)
        s.circle(GRID, end, y, r)
        s.label(end, y, name, 210 if detail else 245)


def door(s, x, y, width, sign=1, double=False):
    r = width // 2 if double else width
    s.line(OPEN, x, y, x, y + sign * r)
    s.arc(x, y, r, 0 if sign > 0 else 270, 90 if sign > 0 else 360)
    if double:
        s.line(OPEN, x + width, y, x + width, y + sign * r)
        s.arc(x + width, y, r, 90 if sign > 0 else 180, 180 if sign > 0 else 270)


def flights(s, x, dy, level):
    """Ground, middle and terminal floor symbols share one stair footprint."""
    a, b = START + dy, TURN + dy
    half = x + BAY // 2
    for side, left in enumerate((x + HALF_WALL, half + WELL // 2)):
        right = left + FLIGHT
        for i in range(STEPS):
            y = a + i * TREAD
            if not side and level != "TOP" and i == 6:
                continue
            s.line(EDGE, left, y, right, y)
        rail = right if not side else left
        s.line(EDGE, rail, a, rail, b)
        center = (left + right) // 2
        if not side and level != "TOP":
            y = a + 6 * TREAD
            s.path(EDGE, (left, y - 110), (center - 80, y), (center, y + 110),
                   (center + 80, y), (right, y + 110))
            s.arrow(center, a + 80, center, y - 130, 145)
            s.label(center, a - 305, "UP", 195)
        if side and level != "GROUND":
            s.arrow(center, a + 80, center, b - 140, 145)
            s.label(center, a - 305, "DN", 195)
    s.label(half, b + 1030, "HALF LANDING", 190)


def desk_pair(s, cx, y):
    for x in (cx - 790, cx + 790):
        s.box(ITEM, x - 720, y - 330, x + 720, y + 330)
        s.circle(ITEM, x, y + 670, 225)


def washroom(s, x, male):
    # Keep both rows of fittings on the side walls. No partition ends on glass.
    bays = 2 if male else 3
    back, front, top = x + 120, x + 1700, REAR - 1050
    s.line(ITEM, back, top, front, top)
    for i in range(bays):
        a = top - i * 1040
        s.line(ITEM, back, a - 1040, front, a - 1040)
        s.line(ITEM, front, a, front, a - 160)
        s.line(ITEM, front, a - 860, front, a - 1040)
        s.line(OPEN, front, a - 160, front - 700, a - 160)
        s.arc(front, a - 160, 700, 180, 270)
        s.box(ITEM, back + 185, a - 730, back + 790, a - 310)
        s.circle(ITEM, back + 630, a - 520, 75)
    if male:
        for y in (15700, 16700):
            s.box(ITEM, x + 4325, y - 200, x + 4680, y + 200)
    s.box(ITEM, x + 4050, 10900, x + 4680, 13100)
    for y in (11400, 12600):
        s.circle(ITEM, x + 4365, y, 210)


def canopy_projection(s):
    """Dashed plan projection of the wide canopy, clear of door swings and steps."""
    # The teaching model supports plain lines only. Finish each run at a
    # corner and omit the fourth edge already shown by the wall and windows.
    left = s.p.lobby_x - s.p.canopy // 2
    right = left + s.p.canopy
    front = s.p.setback - 1500
    for x in (left, right):
        for y in range(front, s.p.setback, 320):
            s.line(EDGE, x, y, x, y + 220)
    for x in range(left, right, 330):
        s.line(EDGE, x, front, x + 240, front)


def plan_sheet(p):
    s = Sheet("01   GROUND FLOOR", p, dict(level=0, width=WIDTH + WALL, depth=DEPTH,
              lobbySetback=p.setback, southWindows=6, rearWindows=6, sectionX=1800, **p.concept))
    # The lobby replaces two whole bays without disturbing either end room
    # or the A-A section through the west office and stair.
    cx = p.lobby_x
    left, right = p.reveal
    grid(s)
    walls = Walls()
    south = [[], [], []]
    rear = []
    rooms = []
    for c in CENTRES:
        part = 0 if c < left else 2 if c > right else 1
        south[part].append((c - p.window // 2, p.window))
        s.window(c, p.setback if part == 1 else 0, True)
        if part != 1:
            rooms.append(c)
    south[1].append((cx - 1050, 2100))
    walls.run(SOUTH, AXES_X[0] - HALF_WALL, left, south[0])
    walls.run(SOUTH + p.setback, left, right, south[1])
    walls.run(SOUTH, right, AXES_X[-1] + HALF_WALL, south[2])
    door(s, cx - 1050, p.setback, 2100, -1, True)
    for c in CENTRES:
        rear.append((c - p.window // 2, p.window))
        s.window(c, REAR, True)
    walls.run(NORTH, AXES_X[0] - HALF_WALL, AXES_X[-1] + HALF_WALL, rear)
    for x in (AXES_X[0], AXES_X[-1]):
        walls.run(x, SOUTH + HALF_WALL, REAR, vertical=True)
    for x in AXES_X[1:-1]:
        if x != cx:
            walls.run(x, SOUTH + HALF_WALL, C1 - HALF_WALL, vertical=True)
        walls.run(x, C2 + HALF_WALL, REAR, vertical=True)

    offices = [(c - 1250, 900) for c in rooms]
    walls.run(C1, HALF_WALL, WIDTH - HALF_WALL, offices + [(left, right - left)])
    for a, width in offices:
        door(s, a, C1 - HALF_WALL, width, -1)
    back_doors = [(x - 750, 1500) if i in (0, len(CENTRES) - 1) else (x - 1250, 900)
                  for i, x in enumerate(CENTRES)]
    walls.run(C2, HALF_WALL, WIDTH - HALF_WALL, back_doors)
    walls.draw(s)
    for a, width in back_doors:
        door(s, a, C2 + HALF_WALL, width, 1, width > 1000)
    for c, name in zip(rooms, ("ADMIN", "OFFICE", "OFFICE", "MEETING"), strict=True):
        s.label(c, 5300, name)
        if name == "MEETING":
            s.box(ITEM, c - 720, 1350, c + 720, 4270)
            for dx in (-1030, 1030):
                for y in (1850, 2810, 3770):
                    s.circle(ITEM, c + dx, y, 185)
        else:
            desk_pair(s, c, 2610)
    for i in (1, 4):
        desk_pair(s, CENTRES[i], 15000)
        s.label(CENTRES[i], 13000, "OFFICE")
    for i in (2, 3):
        washroom(s, i * BAY, i == 3)
        s.label(CENTRES[i] + 350, 14500, "MEN" if i == 3 else "WOMEN")
    for x in (0, 5 * BAY):
        flights(s, x, 0, "GROUND")
    s.label(cx + 1600, 5760, "LOBBY", 310)
    s.label(CENTRES[3], (C1 + C2) // 2, "CORRIDOR", 270)
    # Reception counter, clear of the centre line of approach.
    s.box(ITEM, cx - 4100, 3140, cx - 1600, 3970)
    s.marker("counter divider", cx - 4100, 3510, cx - 1600, 3510)
    s.circle(ITEM, cx - 2850, 4290, 220)
    for x in (cx + 1900, cx + 3200):
        s.box(ITEM, x - 550, 3150, x + 550, 3900)
    for y in (p.setback - 1800, p.setback - 2100, p.setback - 2400):
        s.line(EDGE, cx - 1800, y, cx + 1800, y)
    for x in (cx - 1800, cx + 1800):
        s.line(EDGE, x, p.setback, x, p.setback - 2400)
    if p.canopy == 4200:
        canopy_projection(s)
    s.arrow(cx, p.setback - 3240, cx, p.setback - 1890)
    s.label(cx + 3600, -1050, "ENTRY")
    # A-A cuts the first south window and the ascending west stair flight.
    for y, sign in ((-480, -1), (DEPTH + 480, 1)):
        s.line(CUT, 1800, y, 1800, y + sign * 720)
        s.arrow(1800, y + sign * 360, 2220, y + sign * 360, layer=CUT)
        s.label(1510, y + sign * 360, "A", 260)
    s.dimensions(AXES_X, DEPTH + 1170, DEPTH + 1940)
    s.dimensions([-HALF_WALL, WIDTH + HALF_WALL], DEPTH + 1950, DEPTH + 2760)
    s.dimensions(AXES_Y, -HALF_WALL, -1270, True)
    s.dimensions([0, DEPTH], -1310, -2130, True)
    s.circle(NOTE, WIDTH + 1880, DEPTH - 1200, 680)
    s.arrow(WIDTH + 1880, DEPTH - 1720, WIDTH + 1880, DEPTH - 680, 350)
    s.label(WIDTH + 1880, DEPTH, "N", 290)
    s.caption(14400, -3280, "5 LEVELS   /   C1 " + str(p.window) + " x " + str(p.glass))
    return s


def levels(s, x):
    p = s.p
    for y in [i * p.storey for i in range(p.levels + 1)] + [p.roof + p.parapet]:
        s.path(NOTE, (x, y + 230), (x + 200, y), (x + 400, y + 230))
        s.line(NOTE, x, y + 230, x + 1680, y + 230)
        s.label(x + 1020, y + 445, f"{y / 1000:+.3f}", 210)


def paired_panels(s, sill):
    """Connect adjacent openings with cladding joints behind the downpipes."""
    half = s.p.window // 2
    for i in range(0, len(CENTRES), 2):
        left, right = CENTRES[i] + half, CENTRES[i + 1] - half
        for z in (sill, sill + s.p.glass):
            start = left
            for x in s.p.drains:
                if left < x < right:
                    s.line(EDGE, start, z, x - PIPE_RADIUS, z)
                    start = x + PIPE_RADIUS
            s.line(EDGE, start, z, right, z)


def front_sheet(p):
    top = p.roof + p.parapet
    s = Sheet("03   SOUTH ELEVATION", p, dict(storeys=p.levels, roofLevel=p.roof,
              parapetLevel=top, windows=p.levels * 6, exteriorLevel=p.exterior, **p.concept))
    cx = p.lobby_x
    left, right = p.reveal
    half = p.canopy // 2
    s.path(CUT, (-120, p.exterior), (-120, top), (WIDTH + 120, top), (WIDTH + 120, p.exterior))
    s.line(EDGE, -120, top - 100, WIDTH + 120, top - 100)
    s.line(EDGE, -120, p.roof, WIDTH + 120, p.roof)
    s.line(EDGE, -120, 0, cx - 1800, 0)
    s.line(EDGE, cx + 1800, 0, WIDTH + 120, 0)
    for floor in range(p.levels):
        sill = p.sill + floor * p.storey
        for c in CENTRES:
            s.window(c, sill, False)
        if floor and p.paired:
            paired_panels(s, sill)
    for x in p.drains:
        for side in (x - PIPE_RADIUS, x + PIPE_RADIUS):
            s.line(EDGE, side, 120, side, p.roof)
    s.path(EDGE, (left, 0), (left, p.storey - p.slab), (right, p.storey - p.slab), (right, 0))
    s.box(OPEN, cx - 1050, 0, cx + 1050, 2700)
    s.line(OPEN, cx - 1050, 2100, cx + 1050, 2100)
    s.line(OPEN, cx, 0, cx, 2100)
    s.box(EDGE, cx - half, 2760, cx + half, 2960)
    s.marker("canopy fascia joint", cx - half, 2840, cx + half, 2840, 0, 45)
    # The door frame already draws the centre of the landing edge.
    s.line(EDGE, cx - 1800, 0, cx - 1050, 0)
    s.line(EDGE, cx + 1050, 0, cx + 1800, 0)
    for z in (-150, -300):
        s.line(EDGE, cx - 1800, z, cx + 1800, z)
    for x in (cx - 1800, cx + 1800):
        s.line(EDGE, x, 0, x, p.exterior)
    s.line(CUT, -800, p.exterior, WIDTH + 800, p.exterior)
    levels(s, WIDTH + 520)
    s.dimensions([p.storey * i for i in range(6)] + [top], -120, -1480, True)
    s.dimensions(AXES_X, p.exterior, -1560)
    s.caption(WIDTH // 2, -2590, "6 BAYS   /   LEVELS IN m")
    return s


def section_window(s, x, base):
    for xx in (x, x + 80, x + 160, x + WALL):
        s.line(OPEN, xx, base, xx, base + s.p.glass)


def return_stroke(s, z, left, low, right, high):
    """Hide the far flight only where the nearer stair slab is physically cut."""
    p = s.p
    slope = (high - low) / (right - left)
    def height(x):
        return low + slope * (x - left)

    # Each visible rear stroke falls or stays level towards the north.
    # Intersect it with the rising soffit and each horizontal tread above.
    cursor = left
    for floor in (z + p.storey, z):
        if floor >= (p.levels - 1) * p.storey:
            continue
        underside = floor - p.slab + (left - START) * p.rise / TREAD
        exit_x = left + (low - underside) / (p.rise / TREAD - slope)
        for i in range(STEPS - 1):
            a = max(cursor, START + i * TREAD)
            b = min(right, exit_x, START + (i + 1) * TREAD)
            tread = floor + (i + 1) * p.rise
            if slope < 0:
                a = max(a, left + (tread - low) / slope)
            elif low >= tread:
                continue
            if b - a > 1e-6:
                if a - cursor > 1e-6:
                    s.line(EDGE, cursor, height(cursor), a, height(a))
                cursor = b
    if right - cursor > 1e-6:
        s.line(EDGE, cursor, height(cursor), right, high)


def stair_section(s, z):
    p = s.p
    mid, top = z + p.storey // 2, z + p.storey
    # The near flight and half landing share a continuous cut outline.
    for i in range(STEPS):
        x, y = START + i * TREAD, z + i * p.rise
        s.line(CUT, x, y, x, y + p.rise)
        if i < STEPS - 1:
            s.line(CUT, x, y + p.rise, x + TREAD, y + p.rise)
    start = (START + p.slab * TREAD / p.rise, 0) if z == 0 else (START, z - p.slab)
    s.path(CUT, start, (TURN + TREAD, mid - p.slab), (REAR, mid - p.slab))
    s.line(CUT, TURN, mid, REAR, mid)
    # The last return riser meets the upper floor edge. Do not retrace that edge.
    for i in range(STEPS - 1):
        x, y = TURN - i * TREAD, mid + i * p.rise
        s.line(EDGE, x, y, x, y + p.rise)
        return_stroke(s, z, x - TREAD, y + p.rise, x, y + p.rise)
    return_stroke(s, z, START, top - p.rise - p.slab, TURN, mid - p.slab)
    s.line(EDGE, START, top - p.rise - p.slab, START, top - p.slab)
    s.path(EDGE, (START, z + p.rise), (START, z + 950), (TURN, mid + 950))
    return_stroke(s, z, START, top + 950, TURN, mid + 950)
    s.line(EDGE, TURN, mid + p.rise, TURN, mid + 950)


def face_east(s):
    """Plan north is left on an east-looking section. Move text without flipping glyphs."""
    for index, item in enumerate(s.items):
        t = dict(item)
        if t[0] == "LWPOLYLINE":
            (x, y), _, (u, v), _ = [value for code, value in item if code == 10]
            s.items[index] = rectangle(t[8], DEPTH - u, y, DEPTH - x, v)
        elif t[0] in ("TEXT", "LINE"):
            s.items[index] = [(code, pt(DEPTH - a[0], a[1]) if code in (10, 11) else a)
                              for code, a in item]
        else:
            raise ValueError("Unexpected section geometry")
    for key in ("start", "end"):
        s.edit[key][0] = DEPTH - s.edit[key][0]
    s.edit["delta"][0] *= -1


def section_sheet(p):
    top = p.roof + p.parapet
    s = Sheet("02   SECTION A-A", p, dict(sectionX=1800, floorHeight=p.storey, stairRise=p.rise,
              stairFlights=2 * (p.levels - 1), roofLevel=p.roof, depth=DEPTH))
    s.box(CUT, 0, -p.slab, DEPTH, 0)
    s.line(EDGE, 0, -320, DEPTH, -320)
    s.line(CUT, -1100, p.exterior, 0, p.exterior)
    s.line(CUT, DEPTH, p.exterior, DEPTH + 1100, p.exterior)
    for x in (0, DEPTH):
        s.line(CUT, x, p.exterior, x, -p.slab)
    for i in range(1, 36):
        s.line(EDGE, i * 500, -320, i * 500 + 120, -180)
    for i in range(p.levels):
        z = i * p.storey
        high = z + p.storey
        s.box(CUT, 0, z, WALL, z + p.sill)
        section_window(s, 0, z + p.sill)
        s.box(CUT, 0, z + p.sill + p.glass, WALL, high - p.slab)
        for x in (C1, C2):
            s.box(CUT, x - 120, z + 2100, x + 120, high - p.slab)
            s.box(OPEN, x - 25, z, x + 25, z + 2100)
        for x in (120, C1, C2):
            s.line(EDGE, x - 120, high - 480, x + 120, high - 480)
        s.label(3970, z + 1570, "ADMIN" if i == 0 else "OFFICE", 235)
        s.label(9000, z + 1570, "CORRIDOR", 210)
        if i < p.levels - 1:
            s.box(CUT, 0, high - p.slab, START, high)
            stair_section(s, z)
        else:
            s.box(CUT, 0, high - p.slab, DEPTH, high)
            s.line(EDGE, START, z, START, z + 950)
    # Omit movable furnishings. A plan symbol does not define its vertical
    # profile. Span each corridor between the door heads, below the beams.
    for i in range(p.levels):
        z = i * p.storey + 2700
        a, b = C1 + WALL // 2, C2 - WALL // 2
        if i == 0:
            s.marker("ground corridor ceiling", a, z, b, z)
        else:
            s.line(ITEM, a, z, b, z)
    # North lights follow the half-landings, not the room floor levels.
    low = 0
    for i in range(p.levels - 1):
        base = i * p.storey + p.storey // 2 + p.sill
        s.box(CUT, REAR, low, DEPTH, base)
        section_window(s, REAR, base)
        low = base + p.glass
    s.box(CUT, REAR, low, DEPTH, p.roof - p.slab)
    for x in (0, REAR):
        s.box(CUT, x, p.roof, x + WALL, top)
        s.line(EDGE, x, top - 100, x + WALL, top - 100)
    s.path(EDGE, (WALL, p.roof + 120), (600, p.roof + 120), (DEPTH // 2, p.roof + 288),
           (DEPTH - 600, p.roof + 120), (REAR, p.roof + 120))
    face_east(s)
    s.dimensions([p.storey * i for i in range(6)] + [top], 0, -1580, True)
    levels(s, DEPTH + 550)
    s.dimensions([0, C1, C2, DEPTH], p.exterior, -1450)
    s.caption(9000, -2450, f"2 x 12 RISERS   /   {p.rise} R   /   {TREAD} T")
    return s


def access_hatch(s, dx=0, dy=0, shift=60):
    x, y, u, v = HATCH
    s.box(EDGE, x + dx, y + dy, u + dx, v + dy)
    mid = (y + v) // 2 + dy
    s.marker("hatch panel joint", x + dx, mid, u + dx, mid, 0, shift)


def stair_sheet(p):
    metrics = p.describe()["stair"]
    metrics.update(floorHeight=p.storey, bay=BAY, stairBayAxes=[1, 2], planTranslationY=-C2,
                   detailTranslationX=[0, 7600, 15200])
    s = Sheet("04   WEST STAIR", p, metrics)
    for i, name in enumerate(("GROUND", "TYPICAL", "TOP")):
        x = i * 7600
        grid(s, x)
        walls = Walls()
        lo, hi = x - HALF_WALL, x + BAY + HALF_WALL
        w = p.window
        center = x + BAY // 2
        walls.run(0, lo, hi, [(center - 750, 1500)])
        walls.run(NORTH - C2, lo, hi, [(center - w // 2, w)])
        for side in (x, x + BAY):
            walls.run(side, HALF_WALL, REAR - C2, vertical=True)
        walls.draw(s)
        door(s, center - 750, HALF_WALL, 1500, 1, True)
        for delta in (0, 80, 160, 240):
            s.line(OPEN, center - w // 2, REAR - C2 + delta, center + w // 2, REAR - C2 + delta)
        s.line(OPEN, center, REAR - C2, center, DEPTH - C2)
        flights(s, x, -C2, name)
        if i == 2:
            # The project conflict scenario moves the roof by -delta and this view by +delta.
            access_hatch(s, x, -C2, shift=-60)
            s.label(x + 3850, 1300, "H", 180)
        s.dimensions([x + 120, x + BAY - 120], DEPTH - C2, DEPTH - C2 + 680)
        s.dimensions([x, x + BAY], DEPTH - C2 + 700, DEPTH - C2 + 1320)
        s.dimensions([120, START - C2, TURN - C2, REAR - C2], x - 120, x - 890, True, 190)
        s.label(center, -780, name, 280)
        s.label(center, -1260, f"{FLIGHT} + {WELL} + {FLIGHT}", 210)
    s.caption(10000, -2370, f"STOREY {p.storey}   /   24 x {p.rise} R   /   11 x {TREAD} T PER RUN")
    return s


def roof_sheet(p):
    s = Sheet("05   ROOF DRAINAGE", p, dict(roofLevel=p.roof, parapetLevel=p.roof + p.parapet,
              roofHatch=list(HATCH), width=WIDTH + WALL, depth=DEPTH, drainX=list(p.drains),
              gutterY=[600, 17400], slopePercent=2))
    grid(s)
    s.box(CUT, -HALF_WALL, 0, WIDTH + HALF_WALL, DEPTH)
    s.box(EDGE, HALF_WALL, WALL, WIDTH - HALF_WALL, REAR)
    s.line(EDGE, HALF_WALL, DEPTH // 2, WIDTH - HALF_WALL, DEPTH // 2)
    s.label(CENTRES[3], 9350, "RIDGE")
    for gutter, side in ((600, 1), (DEPTH - 600, -1)):
        s.line(EDGE, 120, gutter, WIDTH - 120, gutter)
        for x in p.drains:
            y = gutter - 180 * side
            s.circle(OPEN, x, y, 125)
            s.line(OPEN, x - 80, y, x + 80, y)
            s.line(OPEN, x, y - 80, x, y + 80)
            s.label(x + (430 if x in AXES_X else 0), gutter + 435 * side, "DP", 200)
        for x in (5700, AXES_X[3] + 900, 23100):
            y = gutter + side * 1140
            s.arrow(x, DEPTH // 2 - side * 940, x, y, 300)
            s.label(x + 520, (y + DEPTH // 2) // 2, "2%", 270)
    access_hatch(s)
    s.label(3270, 12210, "H 900 x 900", 205)
    s.dimensions(AXES_X, DEPTH + 1170, DEPTH + 1940)
    s.dimensions([-HALF_WALL, WIDTH + HALF_WALL], DEPTH + 1950, DEPTH + 2760)
    s.dimensions([0, DEPTH // 2, DEPTH], -120, -1080, True)
    s.dimensions([0, DEPTH], -1170, -1860, True)
    s.caption(14400, -1170, f"SLAB +{p.roof}   /   PARAPET +{p.roof + p.parapet}   /   8 DRAINS")
    return s


def layouts(p):
    if (TURN - START != (STEPS - 1) * TREAD or 2 * FLIGHT + WELL != BAY - WALL
            or p.storey != p.rise * STEPS * 2):
        raise ValueError("Stair geometry does not close")
    sheets = dict(plan=plan_sheet(p), section=section_sheet(p), front=front_sheet(p),
                  stair=stair_sheet(p), roof=roof_sheet(p))
    for sheet in sheets.values():
        sheet.check()
    return sheets
