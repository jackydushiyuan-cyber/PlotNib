"""Expected AutoCAD insertions for the office template and independent round-trip tests.

The input is the ordered geometry of a synthetic Sheet. Existing INSERTs pass through
unchanged. This is not a recognizer for arbitrary user DWGs.
"""
from __future__ import annotations

from collections import Counter
from itertools import product
import math
from pathlib import Path
import sys

sys.path.insert(0, str(Path(__file__).resolve().parent))
from layouts import CANOPIES, ENTRIES, OPEN, WINDOW_WIDTHS, Params, layouts, pt, segment


def _translated(item, layer, dx, dy):
    return [(code, pt(value[0] + dx, value[1] + dy) if code in (10, 11)
             else layer if code == 8 else value) for code, value in item]


def _arc(x, y, r, quadrant):
    return [(0, "ARC"), (8, OPEN), (10, pt(x, y)), (40, r),
            (50, math.radians(quadrant * 90)), (51, math.radians((quadrant + 1) * 90 % 360))]


def symbol(slot, items, i):
    """Return consumed primitive count, block reference and definition, or None."""
    record = dict(items[i])
    if record[8] != OPEN or record[0] not in ("CIRCLE", "LINE"):
        return None
    x, y, _ = record[10]

    def block(name, size, anchor=x):
        insertion = [(0, "INSERT"), (8, OPEN), (2, name), (10, pt(anchor, y)),
                     (41, 1), (42, 1), (43, 1), (50, 0)]
        members = [_translated(item, "0", -anchor, -y) for item in items[i:i + size]]
        return size, insertion, members

    if slot == 4 and record[0] == "CIRCLE" and record[40] == 125:
        if items[i + 1:i + 3] == [segment(OPEN, x - 80, y, x + 80, y),
                                  segment(OPEN, x, y - 80, x, y + 80)]:
            return block("YS_250", 3)
    if slot not in (0, 3) or record[0] != "LINE" or i + 1 == len(items):
        return None
    u, v, _ = record[11]
    if slot == 3 and v == y and u - x in WINDOW_WIDTHS:
        mid = (x + u) // 2
        strokes = [segment(OPEN, x, y + dy, u, y + dy) for dy in (80, 160, 240)]
        strokes.append(segment(OPEN, mid, y, mid, y + 240))
        if items[i + 1:i + 5] == strokes:
            return block("C1_ST", 5, mid)
    if slot == 0 and (u, v) == (x - 700, y) and items[i + 1] == _arc(x, y, 700, 2):
        return block("M1_0700", 2)
    if x == u:
        north = v > y
        radius = abs(v - y)
        if items[i + 1] != _arc(x, y, radius, 0 if north else 3):
            return None
        if slot == 0 and radius == 900:
            return block("M1_0900_N" if north else "M1_0900_S", 2)
        other = x + 2 * radius
        if radius == (750 if north else 1050) and items[i + 2:i + 4] == [
                segment(OPEN, other, y, other, v), _arc(other, y, radius, 1 if north else 2)]:
            return block("M2_1500" if north else "M2_2100", 4, x + radius)
    return None


def check():
    expected = [
        dict(M1_0900_N=4, M1_0900_S=4, M1_0700=5, M2_1500=2, M2_2100=1),
        {}, {}, dict(M2_1500=3, C1_ST=3), dict(YS_250=8),
    ]
    count = 0
    for width, entry, canopy, setback in product(WINDOW_WIDTHS, ENTRIES, CANOPIES, (900, 1500, 1800)):
        sheets = layouts(Params(window=width, entry=entry, canopy=canopy, setback=setback))
        for slot, key in enumerate(("plan", "section", "front", "stair", "roof")):
            sheet = sheets[key]
            definitions, seen = {}, Counter()
            i = 0
            while i < len(sheet.items):
                result = symbol(slot, sheet.items, i)
                if result is None:
                    i += 1
                    continue
                size, reference, members = result
                ref = dict(reference)
                x, y, _ = ref[10]
                assert ref[8] == OPEN and all(dict(part)[8] == "0" for part in members)
                assert size == len(members)
                assert members == definitions.setdefault(ref[2], members)
                assert [_translated(part, OPEN, x, y) for part in members] == sheet.items[i:i + size]
                assert not i <= sheet.edit["index"] < i + size
                assert symbol(slot, sheet.items[i:i + size - 1], 0) is None
                malformed = sheet.items[i:i + size]
                malformed[-1] = _translated(malformed[-1], OPEN, 1, 0)
                assert symbol(slot, malformed, 0) is None
                seen[ref[2]] += 1
                i += size
            assert seen == expected[slot], (key, seen)
        count += 1
    print("PASS editable symbols, repeated definitions and unchanged world geometry in", count, "office variants")


if __name__ == "__main__":
    check()
