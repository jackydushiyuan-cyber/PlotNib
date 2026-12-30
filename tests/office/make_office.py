"""Generate and reopen an anonymous five-sheet AutoCAD 2024 integration fixture.

Only a stock metric acadiso.dwt and the Python standard library are required.
Never accepts an input DWG, arbitrary AutoLISP or user-defined command names.
"""
from __future__ import annotations

import argparse
import hashlib
import json
import math
import os
from pathlib import Path
import re
import shutil
import sys
import tempfile
import uuid

sys.path.insert(0, str(Path(__file__).resolve().parent))
from layouts import LAYERS, SETBACKS, STOREY_HEIGHTS, WINDOW_WIDTHS, Params, layouts
sys.path.insert(0, str(Path(__file__).resolve().parents[2] / "tools"))
from core_console import run_console


def require(ok, message):
    if not ok:
        raise RuntimeError(message)


def digest(path):
    return hashlib.sha256(path.read_bytes()).hexdigest()


def local(path):
    p = path.resolve(strict=True)
    require(not str(p).startswith("\\\\"), "Choose local files and folders")
    return p


def execute(console, drawing, step, commands):
    folder = drawing.parent
    script, log = folder / (step + ".scr"), folder / (step + ".log")
    lines = [
        '(setq valid (and (= (substr (getvar "ACADVER") 1 4) "24.3") '
        '(= (getvar "INSUNITS") 4) (= (getvar "TILEMODE") 1)))',
        *commands,
        r'(if valid (princ "\nOFFICE_VERIFIED"))', "_.QUIT", "_Yes", ""
    ]
    with script.open("xb") as out:
        out.write("\r\n".join(lines).encode("ascii"))
    process = run_console([console, "/i", drawing, "/s", script, "/l", "en-US"], log, 120)
    text = process.text
    require(process.returncode == 0 and re.search(r"^OFFICE_VERIFIED", text, re.M) and
            not re.search(r"^(?:OFFICE_MISMATCH|;\s*(?:error|错误))", text, re.M | re.I),
            f"AutoCAD did not verify {step}. See {log}")
    return text


def number(value):
    require(math.isfinite(value), "Non-finite geometry")
    return f"{value:.12f}".rstrip("0").rstrip(".") + (".0" if int(value) == value else "")


def dxf(fields):
    result = []
    for code, value in fields:
        if isinstance(value, tuple):
            result.append(f"({code} " + " ".join(map(number, value)) + ")")
        else:
            if isinstance(value, str):
                require(re.fullmatch(r"[A-Za-z0-9 .,+%()/_-]+", value), "Unexpected fixture label")
                v = '"' + value + '"'
            else:
                v = str(value) if code in (62, 70, 72, 73, 90, 370) else number(value)
            result.append(f"({code} . {v})")
    return "".join(result)


def make(fields):
    return f"(if valid (setq valid (entmake '({dxf(fields)}))))"


def creation(sheet):
    yield '(setq valid (and valid (not (ssget "_X" \'((67 . 0))))))'
    for layer in sheet.layers():
        color, width = LAYERS[layer]
        yield f'(if (tblsearch "LAYER" "{layer}") (setq valid nil))'
        yield make([(0, "LAYER"), (100, "AcDbSymbolTableRecord"), (100, "AcDbLayerTableRecord"),
                    (2, layer), (70, 0), (62, color), (6, "Continuous"), (370, width)])
    for block, contents in sheet.blocks.items():
        yield f'(if (tblsearch "BLOCK" "{block}") (setq valid nil))'
        yield make([(0, "BLOCK"), (2, block), (70, 0), (10, (0, 0, 0))])
        for item in contents:
            yield make(item)
        yield make([(0, "ENDBLK")])
    for index, item in enumerate(sheet.items):
        yield make(item)
        yield rf'(if valid (princ (strcat "\nOFFICE_ID {index} " (cdr (assoc 5 (entget (entlast)))))))'
    yield '(if valid (command "_.ZOOM" "_Extents"))'
    yield '(if valid (command "_.QSAVE"))'


def verify_item(item, label, entity):
    # TEXT alignment changes the calculated insertion point, so check its anchor (11).
    kind = item[0][1]
    if kind == "DIMENSION":
        dim = dict(item)
        axis = "cadr" if dim[50] else "caddr"
        row = dim[10][0 if dim[50] else 1]
        yield f'(if valid (setq rec (entget {entity})))'
        fields = [(k,v) for k,v in item if k not in (10,50)]
        yield f"(if valid (checkrec rec '({dxf(fields)}) \"{label}\"))"
        yield f'(if (and valid (not (equal ({axis} (assoc 10 rec)) {number(row)} 0.00001))) (bad "{label}"))'
        return
    fields = [(k, v) for k, v in item if k != 100 and not (kind in ("LWPOLYLINE", "TEXT") and k == 10)]
    yield f'(if valid (setq rec (entget {entity})))'
    yield f"(if valid (checkrec rec '({dxf(fields)}) \"{label}\"))"
    if kind == "LWPOLYLINE":
        points = " ".join("(" + " ".join(map(number, v)) + ")" for k, v in item if k == 10)
        yield f"(if valid (checkpoints rec '({points}) \"{label}\"))"


def verification(sheet, handles):
    # Check each model-space handle, geometry and layer, and independently walk
    # every definition. No reliance on selection order for corresponding objects.
    yield '(setq tested 0)'
    yield r'(defun bad (label) (setq valid nil) (princ (strcat "\nOFFICE_MISMATCH " label)))'
    yield ('(defun checkrec (data expect label / pair) (setq tested (1+ tested)) (foreach pair expect '
           '(if (not (equal pair (assoc (car pair) data) 0.000001)) '
           '(bad (strcat label " code " (itoa (car pair)))))) (princ))')
    yield ('(defun checkpoints (data expect label / pts pair) (setq tested (1+ tested)) (foreach pair data '
           '(if (= (car pair) 10) (setq pts (cons (cdr pair) pts)))) '
           '(if (not (equal (reverse pts) expect 0.000001)) (bad label)) (princ))')
    yield f'(setq valid (and valid (= (sslength (ssget "_X" \'((67 . 0)))) {len(sheet.items)})))'
    for layer in sheet.layers():
        color, width = LAYERS[layer]
        yield (f'(if valid (checkrec (entget (tblobjname "LAYER" "{layer}")) '
               f'\'((62 . {color})(370 . {width})) "{layer}"))')
    for block, contents in sheet.blocks.items():
        yield rf'(if valid (princ "\nOFFICE_BLOCK {block}"))'
        yield f'(if valid (setq cursor (tblobjname "BLOCK" "{block}")))'
        for index, item in enumerate(contents):
            yield from verify_item(item, f"{block}-{index}", "(setq cursor (entnext cursor))")
        yield '(if valid (setq cursor (entnext cursor)))'
        yield '(setq valid (and valid (or (null cursor) (= (cdr (assoc 0 (entget cursor))) "ENDBLK"))))'
    for item, handle in zip(sheet.items, handles):
        yield from verify_item(item, handle, f'(handent "{handle}")')
    all_items = list(sheet.items) + [v for group in sheet.blocks.values() for v in group]
    total = len(sheet.layers()) + len(all_items) + sum(e[0][1] == "LWPOLYLINE" for e in all_items)
    yield f'(setq valid (and valid (= tested {total})))'


def draw(console, template, root, key, sheet):
    work = root / "scratch" / key
    work.mkdir(parents=True)
    drawing = work / "sample.dwg"
    shutil.copyfile(template, drawing)
    log = execute(console, drawing, "generate", creation(sheet))
    indexed = re.findall(r"^OFFICE_ID (\d+) ([1-9A-F][0-9A-F]{0,15})\b", log, re.M)
    require([int(i) for i, _ in indexed] == list(range(len(sheet.items))), f"Missing identities for {key}")
    handles = [v for _, v in indexed]
    require(len(set(handles)) == len(handles), f"Duplicate handle in {key}")
    before = digest(drawing)
    execute(console, drawing, "reopen", verification(sheet, handles))
    require(before == digest(drawing), f"Read-only verification changed {key}")
    output = root / "dwg" / (key + ".dwg")
    shutil.copyfile(drawing, output)
    require(digest(output) == before, "Output and reopened drawing differ")
    metadata = sheet.describe(handles)
    metadata.update(file="dwg/" + output.name, sha256=before, reopened=True)
    print(f"{key}: reopened {len(handles)} model entities, edit #{metadata['edit']['handle']}", flush=True)
    return metadata


def generate(console, template, root, params):
    require(root.is_dir() and not any(root.iterdir()), "Supply a fresh empty fixture directory")
    require(template.name.lower() == "acadiso.dwt" and template.is_file(), "Expected a metric stock template")
    original = digest(template)
    sheets = layouts(params)
    manifest = dict(format="plotnib/office-fixture/1", units="mm", purpose="integration test only",
                    parameters=params.describe(), templateSha256=original, sheets={},
                    axes={"plan": f"0,0,0|0,{params.setback},0", "front": f"0,{params.sill},0"},
                    scope="L1-SOUTH")
    (root / "dwg").mkdir()
    try:
        for key, sheet in sheets.items():
            manifest["sheets"][key] = draw(console, template, root, key, sheet)
    finally:
        require(digest(template) == original, "Template changed during test")
    plan = manifest["sheets"]["plan"]["windows"]
    front = manifest["sheets"]["front"]["windows"]
    manifest["pairs"] = []
    for p, f in zip(plan[:6], front[:6]):
        require(p["left"] == f["left"] and p["width"] == f["width"] and
                p["divisions"] == f["divisions"] and f["base"] == params.sill and
                p["base"] in (0, params.setback), "Cross-sheet verification failed")
        manifest["pairs"].append(dict(plan=p["handle"], front=f["handle"], left=p["left"], width=p["width"]))
    require(len(manifest["pairs"]) == 6, "Missing south windows")
    temp = root / "manifest.pending"
    with temp.open("x", encoding="utf8") as stream:
        json.dump(manifest, stream, indent=2, allow_nan=False)
    temp.rename(root / "manifest.json")
    return manifest


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--acad-root", type=Path, required=True)
    parser.add_argument("--template", type=Path, required=True)
    parser.add_argument("--out-parent", type=Path, default=Path(tempfile.gettempdir()))
    parser.add_argument("--window-width", type=int, default=1800, choices=WINDOW_WIDTHS)
    parser.add_argument("--floor-height", type=int, default=3600, choices=STOREY_HEIGHTS)
    parser.add_argument("--setback", type=int, default=1500, choices=SETBACKS)
    args = parser.parse_args()
    require(os.name == "nt", "Windows and AutoCAD 2024 required")
    console = local(args.acad_root / "accoreconsole.exe")
    template = local(args.template)
    require(console.is_file() and template.is_file() and template.name.lower() == "acadiso.dwt",
            "Use AutoCAD 2024 and a trusted stock metric acadiso.dwt")
    params = Params(args.window_width, args.floor_height, args.setback)
    root = local(args.out_parent) / ("office-" + uuid.uuid4().hex[:10])
    root.mkdir()
    print("Isolated directory", root, flush=True)
    generate(console, template, root, params)
    print("PASS", root / "manifest.json", flush=True)


if __name__ == "__main__":
    main()
