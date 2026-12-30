"""Build the inert OfficeData resource from the fixed synthetic layouts.

No DWG template, filename, AutoLISP or user input goes into the resource. This
module runs only at build time. All numbers use little-endian binary encoding.
"""
from __future__ import annotations

import argparse
import gzip
import io
import itertools
import math
import os
from pathlib import Path
import re
import struct
import sys
import tempfile

sys.path.insert(0, str(Path(__file__).resolve().parent))
from layouts import LAYERS, SETBACKS, STOREY_HEIGHTS, WINDOW_WIDTHS, Params, layouts

ORDER = ("plan", "section", "front", "stair", "roof")
LAYERS_BY_ID = ("0", "A-CUT", "A-EDGE", "A-OPEN", "A-GRID", "A-NOTE", "A-ITEM")
BLOCKS_BY_ID = ("C1", "C1_E")
MAGIC = b"DTOF\x02"


def ensure(value, reason):
    if not value:
        raise ValueError(reason)


def u16(value):
    return struct.pack("<H", value)


def words(seq):
    return u16(len(seq)) + struct.pack("<" + str(len(seq)) + "H", *seq)


def point(p):
    ensure(len(p) == 3 and p[2] == 0, "Expected XY coordinates")
    return p[:2]


def encode(entity):
    """Map geometry to a closed set of primitive records. There are no generic DXF fields."""
    e = dict(entity)
    kind = e[0]
    layer = LAYERS_BY_ID.index(e[8])
    extra = b""
    if kind == "LINE":
        op, values = 1, (*point(e[10]), *point(e[11]))
    elif kind == "LWPOLYLINE":
        pts = [v for k, v in entity if k == 10]
        (x, y), b, (u, v), d = pts
        ensure(b == (u, y) and d == (x, v) and x < u and y < v and e[70] == 1, "Expected rectangle")
        op, values = 2, (x, y, u, v)
    elif kind == "CIRCLE":
        op, values = 3, (*point(e[10]), e[40])
    elif kind == "ARC":
        op, values = 4, (*point(e[10]), e[40], e[50], e[51])
    elif kind == "TEXT":
        ensure(e[72] == 1 and e[73] == 2 and re.fullmatch(r"[A-Za-z0-9 .,+%()/_-]{1,96}", e[1]),
               "Expected short centred label")
        op, values = 5, (*point(e[11]), e[40], e[50])
        extra = bytes([len(e[1])]) + e[1].encode("ascii")
    elif kind == "INSERT":
        ensure(e[41] == e[42] == e[43] == 1 and e[50] == 0, "Unexpected insertion transform")
        op, values = 6, point(e[10])
        extra = bytes([BLOCKS_BY_ID.index(e[2])])
    else:
        raise ValueError("Unsupported office primitive")
    ensure(all(math.isfinite(v) and abs(v) < 100000 for v in values), "Bad coordinate")
    return bytes([op, layer]) + struct.pack("<" + "d" * len(values), *values) + extra


def dimension_chains(sheet):
    """Keep the browser strokes. The native writer replaces each exact run with measured objects."""
    out = [u16(len(sheet.dim_specs))]
    previous = 0
    for start, stop, values, origin, row, vertical, height in sheet.dim_specs:
        n = len(values)
        ensure(previous <= start < stop <= len(sheet.items) and 2 <= n <= 64 and
               stop - start == 3 * n and all(a < b for a, b in zip(values, values[1:])) and
               all(dict(e)[8] == "A-NOTE" for e in sheet.items[start:stop]) and
               [dict(e)[1] for e in sheet.items[stop-n+1:stop]] == [str(b-a) for a,b in zip(values, values[1:])],
               "Invalid dimension run")
        out.append(struct.pack("<HHBBddd" + "d" * n, start, stop, n, int(vertical), origin, row, height, *values))
        previous = stop
    return b"".join(out)


def build(entry=0, canopy=2900, paired=False):
    # Both individual primitives and whole sheets are interned. Repeated layouts
    # for independent parameter combinations are represented by two-byte indices.
    shapes, sheets, cases = {}, {}, []
    cache = {}

    def shape(item):
        key = tuple(item)
        if key not in cache:
            data = encode(item)
            cache[key] = shapes.setdefault(data, len(shapes))
        return cache[key]

    for w, h, d in itertools.product(WINDOW_WIDTHS, STOREY_HEIGHTS, SETBACKS):
        bundle = layouts(Params(w, h, d, entry=entry, canopy=canopy, paired=paired))
        ids = []
        for slot, name in enumerate(ORDER):
            s = bundle[name]
            block = ("C1",) if slot == 0 else ("C1_E",) if slot == 2 else ()
            ensure(tuple(s.blocks) == block, "Unexpected block")
            members = [shape(e) for definition in s.blocks.values() for e in definition]
            model = [shape(e) for e in s.items]
            packed = bytes([slot]) + u16(s.edit["index"]) + words(members) + words(model) + dimension_chains(s)
            ids.append(sheets.setdefault(packed, len(sheets)))
        cases.append(struct.pack("<8H", w, h, d, *ids))
    ensure(len(cases) == 210 and 0 < len(shapes) <= 10000 and 0 < len(sheets) <= 1050, "Office data size")
    colors = bytes(value for name in LAYERS_BY_ID[1:] for value in LAYERS[name])
    raw = (MAGIC + colors + u16(len(shapes)) + b"".join(shapes) + u16(len(sheets)) +
           b"".join(sheets) + u16(len(cases)) + b"".join(cases))
    packed = io.BytesIO()
    with gzip.GzipFile(filename="", fileobj=packed, mode="wb", compresslevel=9, mtime=0) as zipped:
        zipped.write(raw)
    result = packed.getvalue()
    ensure(len(raw) <= 2_000_000 and len(result) <= 262144 and gzip.decompress(result) == raw, "Packing failed")
    return result, (len(cases), len(sheets), len(shapes))


def main():
    cli = argparse.ArgumentParser(description=__doc__)
    cli.add_argument("--out", required=True, type=Path)
    args = cli.parse_args()
    target = args.out
    ensure(target.suffix.lower() == ".bin" and not target.is_symlink(), "Choose a .bin output path")
    data, (cases, sheets, shapes) = build()
    target.parent.mkdir(parents=True, exist_ok=True)
    with tempfile.NamedTemporaryFile(dir=target.parent, suffix=".pending", delete=False) as stream:
        stream.write(data)
        staged = Path(stream.name)
    os.replace(staged, target)
    print(f"OfficeData {cases} variants, {sheets} unique sheets, {shapes} primitives, {len(data)} bytes")


if __name__ == "__main__":
    main()
