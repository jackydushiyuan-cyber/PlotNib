"""Exercise DWGOFFICE in Core Console using only fresh copies and a verified local build."""
import argparse
from collections import Counter
import json
import math
import os
from pathlib import Path
import re
import shutil
import sys
import tempfile
import time

HERE = Path(__file__).resolve().parent
sys.path[:0] = [str(HERE), str(HERE / "office")]
import host
from host import check, digest
from layouts import Params, layouts
from native_sheet import native_sheet
from projects import sets
from window_host import reports, verify_pages

SHEETS = ("plan", "section", "front", "stair", "roof")
FORMAT = "plotnib/office-brief/1"
CONCEPT = "plotnib/office-brief/2"
LOADER = '(command "_.NETLOAD" (getenv "PLOTNIB_TEST_OFFICE_DLL"))'


def local(path):
    check(not str(path.absolute()).startswith("\\\\"), "Use a local path")
    p = path.resolve(strict=True)
    check(not str(p).startswith("\\\\"), "Use a local path")
    return p


def brief(params, sha=None, entries=(), *, concept=False):
    data = dict(format=FORMAT, windowWidth=params.window, floorHeight=params.storey,
                lobbySetback=params.setback, sourceSha256=sha, entries=list(entries))
    if concept:
        data.update(format=CONCEPT, entry=params.entry, canopy=params.canopy, paired=params.paired)
    return data


def parameters(data):
    check(isinstance(data, dict) and data.get("format") in (FORMAT, CONCEPT), "Unknown brief format")
    modern = data["format"] == CONCEPT
    check(set(data) == set(brief(Params(), concept=modern)), "Unexpected browser parameter fields")
    return Params(data["windowWidth"], data["floorHeight"], data["lobbySetback"],
                  data.get("entry", 0), data.get("canopy", 2900), data.get("paired", False))


def read_brief(path):
    check(path.is_file() and path.suffix.lower() == ".json" and path.stat().st_size <= 32768,
          "Expected a small office-brief JSON")
    data = json.loads(path.read_text(encoding="utf-8-sig"))
    parameters(data)
    return data


def expected_page(template, report):
    """Only the snapshot and its digest may differ from this build's offline page."""
    # File.ReadAllText strips the UTF-8 BOM but keeps the template's line endings.
    body = template.read_bytes().decode("utf-8-sig").encode()
    slot = b'<script type="application/json" id="dwg-session">null</script>'
    pin = b'<meta name="dwg-report-sha256" content="">'
    check(body.count(slot) == body.count(pin) == 1, "Missing or duplicate review template placeholder")
    data = report.read_bytes().replace(b"<", br"\u003c").replace(b">", br"\u003e").replace(b"&", br"\u0026")
    return body.replace(pin, pin.replace(b'""', b'"'+digest(report).encode()+b'"')).replace(
        slot, slot.replace(b"null", data))


def confirm_project(folder, expected, template):
    names = {k+".dwg" for k in SHEETS}
    check({p.name for p in folder.glob("*.dwg")} == names, "Wrong drawing set")
    check(read_brief(folder/"office-brief.json") == expected, "Submitted parameters or references changed")
    history = sets(folder)
    check(len(history) == 1 and history[0]["Number"] == 1 and not history[0].get("Origin"), "Expected a new p0001")
    if expected["format"] == CONCEPT:
        note = history[0]["Note"]
        check({-1: "左移一跨", 0: "居中", 1: "右移一跨"}[expected["entry"]] in note
              and str(expected["canopy"]) in note and ("两窗一组" if expected["paired"] else "独立窗") in note,
              "Checkpoint does not describe the submitted concept")
    versions = history[0]["Sheets"]
    hashes = {f: digest(folder/f) for f in names}
    check(len(versions) == 5 and {v["Name"]: v["Sha"] for v in versions} == hashes and
          all(v["Version"] == 1 and v["Bytes"] == (folder/v["Name"]).stat().st_size for v in versions),
          "Mismatch between DWG bytes and first checkpoint")
    check(not (folder/".plotnib/project/links.head").exists(), "A suggested match was automatically recorded")
    page, report = folder/"review.html", folder/"review.json"
    host.check_task_page(page, report, template)
    check(page.read_bytes() == expected_page(template, report), "Initial review HTML differs from the build template")
    data = json.loads(report.read_bytes())
    check(data["ReadOnly"] is True and data["Format"] == "plotnib/window-review/1" and data["Mode"] == "suggestions"
          and data["Code"] == "p0001" and data["ProjectId"] == history[0]["id"] and not data["LinkHead"],
          "Review belongs to another checkpoint or already has links")
    check({e["Key"]: e["Value"] for e in data["Sheets"]} == {k: hashes[k] for k in ("plan.dwg", "front.dwg")},
          "Report does not identify the exported plan and elevation")
    rows = sorted(data["Rows"], key=lambda r: r["Plan"]["Left"])
    check(len(rows) == 6 and all(len({r[s+"Handle"] for r in rows}) == 6 for s in ("Plan", "Front")),
          "Expected six independent window pairs")
    width = expected["windowWidth"]
    # Compute recess from the entry centre and measured bay span, independently
    # of the Python layout generator and the resource numbering in OfficeDraft.
    entry_center = 14400 + 4800 * expected.get("entry", 0)
    for i, row in enumerate(rows):
        left = 2400 + 4800*i - width/2
        check(row["Status"] == "exact" and row["Scope"] == "L1-SOUTH" and not row["Stale"]
              and not row.get("Link") and not row.get("Inherited") and not row.get("SourceHeadId")
              and row["PlanName"] == "plan.dwg" and row["FrontName"] == "front.dwg", "Bad suggestion status")
        for side in ("Plan", "Front"):
            measure, axis = row[side], row[side+"Axis"]
            recessed = abs(left + width/2 - entry_center) < 4800
            y = 900 if side == "Front" else (expected["lobbySetback"] if recessed else 0)
            check(axis["Y"] == y and axis["X"] == axis["Degrees"] == 0 and measure["Left"] == left
                  and measure["Right"] == left+width and measure["Divisions"] == [.5],
                  "Window position, setback, width or subdivision mismatch")
    return hashes, rows


def rounded(values):
    return tuple(round(v, 4) if isinstance(v, (int, float)) else v for v in values)


def expected_shape(entity):
    e = dict(entity)
    kind = e[0]
    if kind == "LINE":
        parts = (*e[10][:2], *e[11][:2])
    elif kind == "LWPOLYLINE":
        parts = tuple(x for code, point in entity if code == 10 for x in point[:2])
        parts += parts[:2]
    elif kind == "CIRCLE":
        parts = (*e[10][:2], e[40])
    elif kind == "ARC":
        parts = (*e[10][:2], e[40], math.cos(e[50]), math.sin(e[50]), math.cos(e[51]), math.sin(e[51]))
    elif kind == "TEXT":
        parts = (*e[11][:2], e[40], e[50], e[1])
    elif kind == "INSERT":
        parts = (e[2], *e[10][:2])
    elif kind == "DIMENSION":
        parts = (e[42],)
    else:
        raise ValueError("Unsupported office fixture type")
    return kind, e[8], rounded(parts)


def observed_shape(row):
    kind, parts = row["type"], row["parts"]
    check(not row["partial"] and parts, "Incomplete geometry in a generated drawing")
    values = parts[0][1:]
    if kind == "INSERT":
        placement = row.get("placement")
        check(placement and len(placement) == 4 and rounded(placement[2:]) == (1, 0),
              "Expected an editable unit-scale symbol at " + row["h"])
        values = [row["block"], *placement[:2]]
    elif kind == "DIMENSION":
        check(row.get("measure") is not None and row["measure"] > 0, "Invalid native measurement")
        values = [row["measure"]]
    elif kind == "ARC":
        a, b = values[-2:]
        values = values[:3]+[math.cos(a), math.sin(a), math.cos(b), math.sin(b)]
    elif kind == "TEXT":
        values = values[:5]
    return kind, row["layer"], rounded(values)


def block_part(part, x, y):
    # Snapshot coordinates are WCS. Only a stroke has a list of XY pairs.
    # The remaining fields of circles/arcs are a radius and possibly angles.
    tag, *values = part
    if tag == 0:
        check(len(values) >= 4 and len(values) % 2 == 0, "Malformed block stroke")
        return tag, rounded(v - (x if i % 2 == 0 else y) for i, v in enumerate(values))
    check((tag == 1 and len(values) == 3) or (tag == 2 and len(values) == 5), "Unexpected block primitive")
    shape = [values[0] - x, values[1] - y, values[2]]
    if tag == 2:
        a, b = values[3:]
        check(abs(b - a - math.pi/2) < 1e-5, "Door swing is not a quarter turn")
        shape.extend([math.cos(a), math.sin(a), math.cos(b), math.sin(b)])
    return tag, rounded(shape)


def check_members(rows, model):
    """Independently check every member of each individual block occurrence."""
    tags = {"LINE": 0, "LWPOLYLINE": 0, "CIRCLE": 1, "ARC": 2}
    definitions = {name: Counter((tags[dict(e)[0]], expected_shape(e)[2]) for e in items)
                   for name, items in model.blocks.items()}
    for row in rows:
        if row["type"] != "INSERT":
            continue
        name, x, y = observed_shape(row)[2]
        actual = Counter(block_part(part, x, y) for part in row["parts"])
        check(name in definitions and actual == definitions[name], "Block geometry mismatch at " + row["h"])


def check_dimensions(rows, model):
    # A matching length alone could hide an annotation on the wrong wall. Verify
    # its dimension line and both perpendicular extension lines in the projection.
    pending = [r for r in rows if r["type"] == "DIMENSION"]
    for entity in model.items:
        e = dict(entity)
        if e[0] != "DIMENSION":
            continue
        vertical = e[50] == math.pi/2
        a, b = (e[k][int(vertical)] for k in (13, 14))
        row = e[10][int(not vertical)]

        def fits(r):
            if abs(r["measure"] - e[42]) > 1e-4:
                return False
            line = left = right = False
            for p in r["parts"]:
                if p[0] != 0 or len(p) != 5:
                    continue
                x, y, u, v = rounded(p[1:])
                if vertical:
                    x, y, u, v = y, x, v, u
                if y == v == row and max(x, u) > a and min(x, u) < b:
                    line = True
                if x == u and min(y, v) <= row <= max(y, v):
                    left |= x == a
                    right |= x == b
            return line and left and right

        hits = [i for i, r in enumerate(pending) if fits(r)]
        check(len(hits) == 1, f"Ambiguous or missing dimension between {a}, {b} at {row}")
        pending.pop(hits[0])
    check(not pending, "Unexpected extra dimension")


def check_geometry(path, model, pairs):
    model = native_sheet(SHEETS.index(path.stem), model)
    snapshot, = host.drawing_folder(path).glob("tasks/task-v0001-*.json")
    doc = json.loads(snapshot.read_bytes())
    check(doc["sha"] == digest(path) and doc["unit"] == "Millimeters" and not doc["incomplete"],
          "Reopen returned an incomplete or unrelated snapshot")
    rows = doc["rows"]
    check(len({r["h"] for r in rows}) == len(rows), "Duplicate drawing handle")
    actual = Counter(observed_shape(r) for r in rows)
    wanted = Counter(expected_shape(e) for e in model.items)
    check(actual == wanted, f"{path.name} geometry mismatch: extra {list(actual-wanted)[:2]}, missing {list(wanted-actual)[:2]}")
    check_members(rows, model)
    check_dimensions(rows, model)
    if path.stem in ("plan", "front"):
        side = path.stem.title()
        by_id = {r["h"]: r for r in rows}
        check(len(pairs) == 6 and len({p[side+"Handle"] for p in pairs}) == 6, "Missing matched windows")
        for pair in pairs:
            item = by_id[pair[side+"Handle"]]
            check(item["type"] == "INSERT" and item["block"] == ("C1" if side == "Plan" else "C1_E") and
                  observed_shape(item)[2][1:] == (pair[side]["Left"], pair[side+"Axis"]["Y"]),
                  "Suggested window handle does not match the reopened object")
    return len(rows)


def main():
    ap = argparse.ArgumentParser(description=__doc__)
    ap.add_argument("--acad-root", type=Path, required=True)
    ap.add_argument("--template", type=Path, required=True)
    ap.add_argument("--out-parent", type=Path, default=Path(tempfile.gettempdir()))
    ap.add_argument("--brief", type=Path, help="Optional office-brief JSON saved from the browser")
    ap.add_argument("--concepts", action="store_true", help="Check the concept page, offset lobbies and rejected v2 input")
    ap.add_argument("--local-build", action="store_true", help="Compatibility flag; this test always uses the verified build")
    options = ap.parse_args()
    check(os.name == "nt", "Windows and AutoCAD 2024 required")
    console = local(options.acad_root/"accoreconsole.exe")
    template = local(options.template)
    check(template.name.lower() == "acadiso.dwt" and template.is_file(), "Use a stock metric acadiso.dwt")
    parent = local(options.out_parent)
    check(parent.is_dir() and not any(c in str(parent) for c in '";\r\n\t'), "Use a simple local test output path")
    started = time.monotonic()
    root = Path(tempfile.mkdtemp(prefix="dt-start-", dir=parent))
    print("Isolated office launch", root, flush=True)
    seed = root/"seed.dwg"
    original = digest(template)
    shutil.copyfile(template, seed)
    saved = {template: original, seed: original}
    out = root/"project output"
    out.mkdir()
    sentinel = out/"existing.txt"
    sentinel.write_bytes(b"existing content")
    saved[sentinel] = digest(sentinel)
    pinned = host.check_bundle(root)
    saved.update(pinned)
    os.environ["PLOTNIB_TEST_OFFICE_DLL"] = str(root/"PlotNib.dll")
    print("Verified local DLL", host.VERSION, pinned[root/"PlotNib.dll"], flush=True)

    def put(name, data):
        path = root/name
        path.write_bytes(json.dumps(data, indent=2).encode())
        saved[path] = digest(path)
        return path

    invalid = put("extra field.json", dict(brief(Params()), unsupported=True))
    other = brief(Params(2100, 3360, 900), "9"*64, ["sample-window", "sample-height"])
    scenarios = [("default", "DEFAULT", brief(Params()), False),
                 ("variant", str(put("other parameters.json", other)), other, True)]
    if options.concepts:
        for label, values in (("left", Params(2100, 3840, 900, -1, 4200, True)),
                              ("right", Params(1500, 3360, 1800, 1, 2900, False))):
            choice = brief(values, "b"*64, ["window-spec"], concept=True)
            scenarios.append((label, str(put(label+" concept.json", choice)), choice, True))
    if options.brief:
        source = local(options.brief)
        supplied = read_brief(source)
        saved[source] = digest(source)
        local_file = root/"browser export.json"
        shutil.copyfile(source, local_file)
        saved[local_file] = saved[source]
        scenarios.append(("browser", str(local_file), supplied, True))

    def unchanged():
        for path, pin in saved.items():
            check(path.is_file() and digest(path) == pin, "Input or published result changed: " + path.name)

    def run(drawing, phase, commands, required):
        unchanged()
        begin = time.monotonic()
        sample = r'(princ (strcat "\nSTART_SAMPLE_" (getvar "DWGNAME") "_" (itoa (getvar "DBMOD"))))'
        log = host.run(console, drawing, phase, [sample, *commands, sample], loader=LOADER)
        unchanged()
        # Core Console echoes the evaluated string after princ on the same line.
        state = re.findall(r"^START_SAMPLE_([a-z]+\.dwg)_(\d+)", log, flags=re.I | re.M)
        check(len(state) == 2 and state[0] == state[1] and state[0][0].lower() == drawing.name,
              "Command sequence incomplete, active drawing changed or DBMOD changed in "+phase)
        for token in required:
            check(token in log, f"Missing {token} in {drawing.parent / (phase+'.log')}")
        print("PASS", phase, f"{time.monotonic()-begin:.1f}s", flush=True)
        return log

    attempt = run(seed, "decline", ["DWGOFFICE", str(invalid), "DWGOFFICE", "DEFAULT", str(out), "CANCEL"],
                  ["DWGOFFICE_REJECTED", "DWGOFFICE_CANCELLED"])
    check("DWGOFFICE_CREATED" not in attempt and list(out.iterdir()) == [sentinel],
          "A rejected or cancelled brief created output")
    if options.concepts or any(s[2]["format"] == CONCEPT for s in scenarios):
        wrong = put("invalid concept.json", dict(brief(Params(), concept=True), entry=2))
        attempt = run(seed, "concept", ["DWGCONCEPT", "DWGOFFICE", str(wrong)],
                      ["DWGCONCEPT_PAGE ", "DWGOFFICE_REJECTED"])
        check("DWGOFFICE_CREATED" not in attempt and list(out.iterdir()) == [sentinel],
              "Invalid concept created output")
        page, = (root/"concept-temp/PlotNib-pages").glob("concept-*.html")
        check("DWGCONCEPT_PAGE "+str(page) in attempt and
              page.read_bytes() == (host.ROOT/"build/concept.html").read_bytes(),
              "Concept command returned a different path or stale HTML")
        saved[page] = digest(page)
    cases = {}
    for tag, token, spec, full in scenarios:
        prior = set(out.iterdir())
        log = run(seed, "create-"+tag, ["DWGOFFICE", token, str(out), "CREATE"], ["DWGOFFICE_CREATED "])
        folder, = set(out.iterdir()) - prior
        check(folder.name.startswith("Office-") and folder.is_dir() and folder.resolve().parent == out and
              "DWGOFFICE_CREATED "+str(folder) in log, "Wrong published office path")
        hashes, rows = confirm_project(folder, spec, root/"collaborate.html")
        for name in [*hashes, "office-brief.json", "review.json", "review.html"]:
            saved[folder/name] = digest(folder/name)
        params = parameters(spec)
        model = layouts(params)
        counts = {}
        for key in (SHEETS if full else ("plan",)):
            file = folder/(key+".dwg")
            steps, expected = ["DWGCONTEXT"], ["PLOTNIB_CONTEXT "]
            if key == "plan":
                steps += ["DWGPVERIFY", "DWGWINREVIEW", "front.dwg", "L1-SOUTH",
                          f"0,0,0|0,{params.setback},0", "0,900,0"]
                expected += ["PLOTNIB_SET_VERIFY 1 sheets=5 issues=0", "links=0 stale=0 inherited=0",
                             "PLOTNIB_WINDOW_SUGGEST rows=6 exact=6"]
            run(file, "reopen-"+key, steps, expected)
            counts[key] = check_geometry(file, model[key], rows)
        verify_pages(folder)
        review_dir = folder/".plotnib/project/reviews"
        check(Counter(p.read_bytes() for p in review_dir.glob("windows-*.html")) ==
              Counter(expected_page(root/"collaborate.html", p) for p in review_dir.glob("windows-*.json")),
              "Reopened review HTML differs from the build template")
        repeated = reports(folder)["suggestions", "p0001"]
        def evidence(entries):
            keys = ("PlanHandle", "FrontHandle", "PlanAxis", "FrontAxis", "Plan", "Front", "Status")
            return [tuple(x[k] for k in keys) for x in sorted(entries, key=lambda x: x["Plan"]["Left"])]
        baseline = json.loads((folder/"review.json").read_bytes())
        check(repeated and all(evidence(r["Rows"]) == evidence(rows) and
                               r["Warnings"] == baseline["Warnings"] for r in repeated),
              "Reopened office disagrees with first six suggestions")
        check(confirm_project(folder, spec, root/"collaborate.html")[0] == hashes, "Reopen changed project history")
        cases[tag] = dict(reopened=counts, matches=len(rows), stored=hashes)
    unchanged()
    check(not (root/".plotnib").exists(), "Carrier drawing unexpectedly enrolled in history")
    duration = round(time.monotonic()-started, 1)
    result = dict(version=host.VERSION, dll=pinned[root/"PlotNib.dll"], seconds=duration, cases=cases)
    (root/"test-result.json").write_text(json.dumps(result, indent=2), encoding="utf8")
    print(f"PASS DWGOFFICE: {len(cases)} generated projects, first checkpoints, matched windows, cancellation and invalid brief in {duration}s")


if __name__ == "__main__":
    main()
