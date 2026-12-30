"""Project anonymous teaching layouts to the same WCS primitives as DWGCONTEXT."""
from itertools import product
import json
from math import tau
from pathlib import Path
import subprocess
import sys

HERE = Path(__file__).resolve().parent
sys.path.insert(0, str(HERE.parent / "office"))
from layouts import Params, layouts


def part(record, dx=0, dy=0):
    row = dict(record)
    x, y = row[10][:2]
    x, y = x + dx, y + dy
    if row[0] == "LINE":
        return [0, x, y, row[11][0] + dx, row[11][1] + dy]
    if row[0] == "LWPOLYLINE":
        pts = [(p[0] + dx, p[1] + dy) for k, p in record if k == 10]
        return [0] + [v for point in pts + pts[:1] for v in point]
    if row[0] == "ARC":
        return [2, x, y, row[40], row[50], row[50] + (row[51] - row[50]) % tau]
    if row[0] == "CIRCLE":
        return [1, x, y, row[40]]
    if row[0] == "TEXT":
        return [4, x, y, row[40], row[50], row[1], 1, 2, 1]
    raise ValueError(row[0])


def snapshot(p):
    drawings = []
    for n, (name, scene) in enumerate(layouts(p).items(), 1):
        rows = []
        for i, item in enumerate(scene.items, 1):
            row = dict(item)
            if row[0] == "INSERT":
                parts = [part(child, *row[10][:2]) for child in scene.blocks[row[2]]]
            else:
                parts = [part(item)]
            rows.append(dict(h=f"{i:X}", type=row[0], layer=row[8], parts=parts, partial=False,
                             locked=False, block=row.get(2), text=row.get(1)))
        layers = [dict(name=l, off=False) for l in ["0", *scene.layers()]]
        drawing = dict(name=name + ".dwg", format="dwg-context/1", sha=str(n) * 64, unit="Millimeters",
                       layers=layers, selected=[], incomplete=0, rows=rows)
        drawings.append(dict(version=1, drawing=drawing))
    return dict(format="plotnib/set-view/1", project="b"*64, code="p0001", drawings=drawings)


if __name__ == "__main__":
    # One process, no test drawings on disk. Cases deliberately enumerate the
    # published dimensions rather than the set reported by the checker itself.
    with subprocess.Popen(["node", str(HERE / "checks.cjs")], stdin=subprocess.PIPE) as process:
        for window, storey, setback in product(range(1500, 2101, 100), (3360, 3600, 3840), range(900, 1801, 100)):
            doc = dict(window=window, storey=storey, setback=setback, model=snapshot(Params(window, storey, setback)))
            process.stdin.write(json.dumps(doc, ensure_ascii=False, separators=(",", ":")).encode() + b"\n")
        process.stdin.close()
        raise SystemExit(process.wait())
