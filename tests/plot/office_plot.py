"""Print a new DWGOFFICE p0001 on copies, with the installed AutoCAD PDF driver."""
import argparse
from collections import Counter
import json
import os
from pathlib import Path
import re
import shutil
import subprocess
import sys
import tempfile
import time

import pdfplumber
from PIL import Image, ImageChops

sys.path.insert(0, str(Path(__file__).resolve().parents[1]))
import host
from host import check, digest

KEYS = ("plan", "section", "front", "stair", "roof")
PAPER = "ISO_full_bleed_A3_(420.00_x_297.00_MM)"
DEVICE = "DWG To PDF.pc3"
CTB = "monochrome.ctb"
MM = 25.4 / 72


def local(path):
    check(not str(path.absolute()).startswith("\\\\"), "Local paths only")
    full = path.resolve(strict=True)
    check(not str(full).startswith("\\\\"), "Local paths only")
    return full


def source_files(project):
    # Never use file names from JSON to construct paths or commands.
    checked = {}

    def pin(p, limit):
        check(p.is_file() and not p.is_symlink() and p.resolve() == p and
              0 < p.stat().st_size <= limit, "Unexpected input: "+p.name)
        checked[p] = digest(p)
        return checked[p]

    log = project/".plotnib/project/log"
    check(log.is_dir() and log.resolve() == log, "Missing project history")
    stamps = list(log.glob("*.json"))
    check(len(stamps) == 1, "Use a fresh DWGOFFICE project with only p0001")
    stamp = stamps[0]
    fingerprint = pin(stamp, 1024*1024)
    check(stamp.stem == "00000001-"+fingerprint, "Project checksum mismatch")
    data = json.loads(stamp.read_bytes())
    files = data["Sheets"]
    check(data["Format"] == "plotnib/project/1" and data["Number"] == 1 and not data["Parent"]
          and len(files) == len(KEYS) and {s["Name"] for s in files} == {k+".dwg" for k in KEYS},
          "Expected exactly the five p0001 drawings")
    for key in KEYS:
        path = project/(key+".dwg")
        entry = next(s for s in files if s["Name"] == path.name)
        check(entry["Version"] == 1 and pin(path, 16*1024*1024) == entry["Sha"]
              and entry["Bytes"] == path.stat().st_size, "Drawing differs from p0001: "+path.name)
    pin(project/"office-brief.json", 32768)
    pin(project/"review.json", 1024*1024)
    pin(project/"review.html", 8*1024*1024)
    return checked, fingerprint


def commands(key):
    # Use model extents and a seven-millimetre inset on the limiting axis.
    # Never issue SETVAR or save page settings. All file names are fixed literals.
    setup = (
        '(progn (command "_.REGEN") (setq dlo (getvar "EXTMIN") dhi (getvar "EXTMAX") '
        'dw (- (car dhi) (car dlo)) dh (- (cadr dhi) (cadr dlo)) '
        'pad (* 7.0 (max (/ dw 406.0) (/ dh 283.0))) '
        f'dfile (strcat (getvar "DWGPREFIX") "pdf/{key}.pdf")) '
        '(princ "\\nDT_FRAME ") (princ (fix (* dw 10))) (princ " ") (princ (fix (* dh 10))) (princ))')
    labels = (
        '(progn (setq dlabels (ssget "_X" (list (cons 0 "TEXT") (cons 410 (getvar "CTAB"))))) '
        '(if dlabels (progn (setq i (sslength dlabels)) (repeat i (setq i (1- i)) '
        '(princ "\\nDT_TEXT:") (princ (cdr (assoc 1 (entget (ssname dlabels i)))))))) (princ))')
    plot = (
        '(if (and (= (getvar "PSTYLEMODE") 1) (= (getvar "TILEMODE") 1) '
        '(= (getvar "INSUNITS") 4) (> dw 0) (> dh 0) (not (findfile dfile))) '
        f'(command "_.-PLOT" "_Y" "" "{DEVICE}" "{PAPER}" "_M" "_L" "_N" "_W" '
        '"_non" (list (- (car dlo) pad) (- (cadr dlo) pad)) '
        '"_non" (list (+ (car dhi) pad) (+ (cadr dhi) pad)) '
        f'"_F" "_C" "_Y" "{CTB}" "_Y" "_W" dfile "_N" "_Y"))')
    done = '(progn (if (findfile dfile) (princ "\\nDT_PLOT_OK")) (princ))'
    return setup, [labels, plot, done]


def ink_bounds(page, path, image_path):
    raster = shutil.which("pdftoppm")
    if raster:
        subprocess.run([raster, "-singlefile", "-r", "120", "-png", str(path), str(image_path.with_suffix(""))],
                       check=True, timeout=60, creationflags=subprocess.CREATE_NO_WINDOW)
        with Image.open(image_path) as source:
            image = source.convert("RGB")
    else:
        image = page.to_image(resolution=120).original.convert("RGB")
        image.save(image_path)
    red, green, blue = image.split()
    check(not (ImageChops.difference(red, green).getbbox() or ImageChops.difference(red, blue).getbbox()),
          "Coloured ink detected")
    box = red.point(lambda x: 255 if x < 220 else 0).getbbox()
    check(box, "Empty printed page")
    x0, y0, x1, y1 = box
    return (420*x0/image.width, 297*y0/image.height, 420*(image.width-x1)/image.width,
            297*(image.height-y1)/image.height)


def inspect_pdf(path, image, model, labels):
    scale = max(model[0]/406, model[1]/283)
    with pdfplumber.open(path) as pdf:
        check(len(pdf.pages) == 1 and "pdfplot" in pdf.metadata.get("Producer", "").lower(),
              "Expected one native AutoCAD PDF page")
        page = pdf.pages[0]
        paper = [page.width*MM, page.height*MM]
        check(abs(paper[0]-420) < .6 and abs(paper[1]-297) < .6, "Expected A3 landscape")
        paths = [v for v in page.lines+page.curves+page.rects if v["stroke"]]
        check(len(paths) >= 70 and not page.images, "Missing vectors or rasterized drawing")
        # SHX notes are optional in AutoCAD. If present, check every occurrence
        # against the actual model, including repeated dimensions and room names.
        notes = Counter(a["contents"] for a in page.annots if (a.get("title") or "").startswith("AutoCAD SHX"))
        if notes:
            check(notes == labels, "AutoCAD SHX notes differ from the model's TEXT labels")
        weights = Counter(round(v["linewidth"]*MM, 3) for v in paths)
        check(len(weights) >= 3 and min(weights) <= .20 and max(weights) >= .35,
              "Missing thin or heavy vector strokes")
        left, top, right, bottom = ink_bounds(page, path, image)
        gaps = [left, top, right, bottom]
        check(4.5 <= min(gaps) <= 11 and abs(left-right) < 5 and abs(top-bottom) < 5,
              f"Unexpected margins or clipping: {gaps}")
        check(abs(420-left-right-model[0]/scale) < 5 and abs(297-top-bottom-model[1]/scale) < 5,
              "Ink extent differs from the model's fitted frame")
        return dict(paper_mm=[round(v, 2) for v in paper], paths=len(paths), strokes_mm=weights,
                    model_texts=labels.total(), matched_shx_notes=notes.total() if notes else None,
                    margins_ltrb_mm=[round(v, 2) for v in gaps], fit_denominator=round(scale, 3),
                    model_mm=list(model), producer=pdf.metadata["Producer"], pdf_sha256=digest(path))


def main():
    ap = argparse.ArgumentParser(description=__doc__)
    ap.add_argument("--acad-root", type=Path, required=True)
    ap.add_argument("--project", type=Path, required=True, help="Trusted, fresh DWGOFFICE project directory")
    ap.add_argument("--out-parent", type=Path, default=Path(tempfile.gettempdir()))
    args = ap.parse_args()
    check(os.name == "nt", "Windows and AutoCAD 2024 required")
    console = local(args.acad_root/"accoreconsole.exe")
    project, parent = local(args.project), local(args.out_parent)
    check(parent.is_dir() and parent != project and project not in parent.parents,
          "Choose an output parent outside the input project")
    pins, stamp = source_files(project)
    started = time.monotonic()
    root = Path(tempfile.mkdtemp(prefix="dt-office-plot-", dir=parent))
    print("Isolated print", root, flush=True)
    (root/"pdf").mkdir()
    (root/"preview").mkdir()
    for key in KEYS:
        src = project/(key+".dwg")
        dst = root/src.name
        shutil.copyfile(src, dst)
        check(digest(dst) == pins[src], "Changed input during copy")
        pins[dst] = pins[src]
    sheets = {}
    for key in KEYS:
        carrier = root/(key+".dwg")
        check(digest(carrier) == pins[carrier], "Test drawing changed before opening")
        loader, steps = commands(key)
        log = host.run(console, carrier, "plot-"+key, steps, loader=loader)
        frames = re.findall(r"^DT_FRAME (\d+) (\d+)", log, re.M)
        check(len(frames) == 1 and re.search(r"^DT_PLOT_OK", log, re.M), "No completed plot for "+key)
        pdf = root/"pdf"/(key+".pdf")
        labels = Counter(re.findall(r"^DT_TEXT:([^\r\n]+)", log, re.M))
        check(labels, "Missing model-space labels for "+key)
        info = inspect_pdf(pdf, root/"preview"/(key+".png"), [int(x)/10 for x in frames[0]], labels)
        info["dwg_sha256"] = pins[carrier]
        info["temporary_cleanup_warning"] = "Can't delete temp file" in log
        info["temporary_cleanup_recovered"] = "PLOTNIB_STDOUT_CLEANUP " in log
        sheets[key] = info
        print("PASS", key, info["paths"], "paths, margins (mm)", info["margins_ltrb_mm"], flush=True)
    check(all(digest(path) == token for path, token in pins.items()), "Original or copy changed")
    check(len({v["pdf_sha256"] for v in sheets.values()}) == 5, "Five distinct PDFs required")
    summary = dict(p0001=stamp, device=DEVICE, style=CTB, media=PAPER, seconds=round(time.monotonic()-started, 1),
                   renderer="pdftoppm" if shutil.which("pdftoppm") else "pdfplumber", sheets=sheets)
    (root/"plot-result.json").write_text(json.dumps(summary, indent=2), encoding="utf8")
    print("PASS 5 native PDF plots in", summary["seconds"], "seconds")


if __name__ == "__main__":
    main()
