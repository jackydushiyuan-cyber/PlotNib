"""Optional private test with a trusted millimetre block library, never uploaded.

Keep the output folder private. It contains copies of the library and its geometry.
The default exercises the catalogue only. Pass --seating for the five-drawing test.
"""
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

HERE = Path(__file__).resolve().parent
sys.path.insert(0, str(HERE))
import host
import office_start as start
from host import check, digest
from office_start import local
from projects import sets, snapshot


def embedded(page):
    slot = '<script type="application/json" id="dwg-session">'
    content = page.read_text(encoding="utf8")
    check(content.count(slot) == 1, "Ambiguous catalogue")
    return json.loads(content.split(slot)[1].split("</script>")[0])


def main():
    ap = argparse.ArgumentParser(description=__doc__)
    for name in ("acad-root", "out-parent", "template", "library"):
        ap.add_argument("--"+name, type=Path, required=True)
    ap.add_argument("--desk", required=True)
    ap.add_argument("--chair", required=True)
    ap.add_argument("--brief", type=Path, default=HERE/"brief/office-manual.json")
    ap.add_argument("--seating", action="store_true")
    args = ap.parse_args()
    console, parent, template, lib, brief = [local(p) for p in (
        args.acad_root/"accoreconsole.exe", args.out_parent, args.template, args.library, args.brief)]
    check(template.name.lower() == "acadiso.dwt" and lib.suffix.lower() == ".dwg" and
          6 <= lib.stat().st_size <= 128*1024*1024, "Specify a stock template and trusted DWG library")
    out = Path(tempfile.mkdtemp(prefix="dt-catalogue-", dir=parent)).resolve()
    print(out, flush=True)
    seed, drawing, spec = out/"empty.dwg", out/"local.dwg", out/"brief.json"
    pinned = host.check_bundle(out)
    for a, b in [(lib, drawing), (template, seed), (brief, spec)]:
        pinned[a] = digest(a)
        shutil.copyfile(a, b)
        pinned[b] = digest(b)
        check(pinned[a] == pinned[b], "Copy changed")
    os.environ["PLOTNIB_TEST_FURNITURE_DLL"] = str(out/"PlotNib.dll")
    def run(title, commands, require, active=seed):
        loader = '(command "_.NETLOAD" (getenv "PLOTNIB_TEST_FURNITURE_DLL"))'
        state = r'(princ (strcat "\nSEAT_DBMOD_" (itoa (getvar "DBMOD"))))'
        log = host.run(console, active, title, [state, *map(str, commands), state], loader=loader)
        check(require in log, f"Missing {require} in {title}\n{log[-900:]}")
        states = re.findall(r"^SEAT_DBMOD_(\d+)", log, re.M)
        check(len(states)==2 and states[0] == states[1], f"Active drawing changed in {title}: {states}")
        check(all(digest(p) == h for p,h in pinned.items()), f"Protected input changed in {title}")
        print("PASS", title, flush=True)
        return log
    run("cancel", ["DWGLIBRARY", "CANCEL"], "DWGLIBRARY_CANCELLED")
    run("current", ["DWGLIBRARY", seed, out], "DWGLIBRARY_REJECTED")
    run("cancel-directory", ["DWGLIBRARY", drawing, "CANCEL"], "DWGLIBRARY_CANCELLED")
    check(not list(out.glob("library-*.html")), "Published on failure or cancellation")
    run("catalogue", ["DWGLIBRARY", drawing, out], "DWGLIBRARY_READY")
    page, = out.glob("library-*.html")
    data = embedded(page)
    check(data["sha"] == pinned[lib] and data["library"] is True and data["name"] == drawing.name and
          data["selected"] == [] and all(r["type"]=="INSERT" for r in data["rows"]), "Wrong source or scope")
    pinned[page] = digest(page)
    run("same", ["DWGLIBRARY", drawing, out], "DWGLIBRARY_READY")
    check(len(list(out.glob("library-*.html")))==1, "Unexpected second copy of the same page")
    check(not (out/".plotnib").exists() and not list(out.glob("Office-*")), "History or project created on preview")
    subprocess.run(["node",str(HERE/"furniture-page.cjs"),str(page),str(out),args.desk,args.chair],
                   check=True, timeout=170)
    selected, = out.glob("desk-page-*/selected-1440.json")
    pinned[selected] = digest(selected)
    rows = data["rows"]
    results = dict(blocks=len(rows), previews=sum(bool(r.get("placement")) for r in rows),
                   selection=digest(selected), guardedInput=True, library=pinned[lib], plugin=pinned[out/"PlotNib.dll"])
    if args.seating:
        results.update(seating(run,out,spec,drawing,selected))
    (out/"verification.json").write_text(json.dumps(results,indent=2)+"\n",encoding="utf8")
    print("PASS library and workbench", results, flush=True)


def verify_seats(plan, brief, selection):
    """Match all non-furniture entities including symbols and dimension projections."""
    expected = start.native_sheet(0, start.layouts(start.parameters(brief))["plan"])
    shapes = Counter(start.expected_shape(e) for e in expected.items)
    for y in (2610, 15000):
        for center in ((2400, 7200, 21600) if y == 2610 else (7200, 21600)):
            for x in (center-790, center+790):
                a,b,c,d = x-720,y-330,x+720,y+330
                for shape in [("LWPOLYLINE","A-ITEM",(a,b,c,b,c,d,a,d,a,b)), ("CIRCLE","A-ITEM",(x,y+670,225))]:
                    check(shapes[shape] == 1, "Wrong teaching placeholder: "+repr(shape))
                    del shapes[shape]
    records = snapshot(plan,1)
    task, = host.drawing_folder(plan).glob("tasks/task-v0001-*.json")
    doc = json.loads(task.read_bytes())
    check(doc["unit"]=="Millimeters" and not doc["incomplete"] and len(doc["layers"])==8,
          "Unexpected units, incomplete context or extra layers")
    selected = {}
    for role in ("desk","chair"):
        rows = [r for r in records.values() if r.get("block")==selection[role]["name"]]
        check(len(rows)==10 and all(r["type"]=="INSERT" and r["layer"]=="A-ITEM" and
              r.get("placement") and not r["partial"] and r["parts"] for r in rows),
              "Expected ten independent editable "+role+" symbols with full geometry")
        selected[role] = sorted(rows,key=lambda r:(r["placement"][1],r["placement"][0]))
    ids = {r["h"] for group in selected.values() for r in group}
    unchanged = [r for h,r in records.items() if h not in ids]
    other = Counter(start.observed_shape(r) for r in unchanged)
    check(len(ids)==20 and len(records)==len(expected.items) and other==shapes, "Non-furniture geometry changed")
    start.check_members(unchanged,expected)
    start.check_dimensions(unchanged,expected)
    check(sum(r.get("block")=="C1" for r in records.values())==12, "Window block lost")
    return records, [group[0]["h"] for group in selected.values()]


def seating(run, out, spec, drawing, selected):
    selection = json.loads(selected.read_bytes())
    opts = ["DWGOFFICE", "SEATS", spec]
    stale, invalid, wrong = (out/name for name in ("stale.json", "invalid.json", "wrong.json"))
    stale.write_text(json.dumps(dict(selection,library="0"*64)), encoding="utf8")
    invalid.write_text('{"desk":null,'+json.dumps(selection)[1:], encoding="utf8")
    swapped = dict(selection, desk=dict(selection["desk"],handle=selection["chair"]["handle"]))
    repeated = out/"one-handle.json"
    repeated.write_text(json.dumps(swapped),encoding="utf8")
    swapped["chair"] = dict(selection["chair"],handle=selection["desk"]["handle"])
    wrong.write_text(json.dumps(swapped),encoding="utf8")
    run("cancel-seats", [*opts,selected,drawing,out,"NO"], "DWGOFFICE_CANCELLED")
    run("changed", [*opts,stale,drawing], "DWGOFFICE_REJECTED")
    run("duplicate", [*opts,invalid], "DWGOFFICE_REJECTED")
    run("one-handle", [*opts,repeated], "DWGOFFICE_REJECTED")
    run("wrong-instance", [*opts,wrong,drawing,out,"CREATE"], "DWGOFFICE_REJECTED")
    check(not list(out.glob("Office-*")) and not (out/".plotnib").exists(), "Partial project published")
    run("seats", [*opts,selected,drawing,out,"CREATE"], "DWGOFFICE_CREATED ")
    folder, = out.glob("Office-*")
    plan = folder/"plan.dwg"
    brief = start.read_brief(spec)
    hashes, pairs = start.confirm_project(folder,brief,out/"collaborate.html")
    check(json.loads((folder/"office-furniture.json").read_bytes())==selection,
          "Furniture provenance changed, leaked a path or lost handles")
    sidecars = {p:digest(p) for p in folder.iterdir() if p.suffix in (".json",".html")}
    shutil.copytree(folder, out/"example", ignore=shutil.ignore_patterns("*.lock","*.tmp","*.log"))
    run("set-view", ["DWGSETVIEW", "ALL", "DWGPVERIFY"],
        "PLOTNIB_SET_VIEW p0001 sheets=5", active=plan)
    edited = run("read-plan", ["DWGCONTEXT","DWGWTSCAN","ALL","DWGPVERIFY"],
                 "PLOTNIB_SET_VERIFY 1 sheets=5 issues=0", active=plan)
    check("PLOTNIB_TRIAL_SCAN p0001 sheets=5 compatible=5" in edited, "Not all five drawings support trial edits")
    before, handles = verify_seats(plan,brief,selection)
    move = dict(format="plotnib/1", base=hashes["plan.dwg"], title="调整一组桌椅",
                operations=[dict(op="move",handle=h,by=[0,120]) for h in handles])
    package = dict(format="plotnib/trial/1", project=sets(folder)[0]["id"], title="仅试排",
                   drawings=[dict(sheet="plan.dwg",plan=move)])
    path = out/"move-pair.json"
    path.write_text(json.dumps(package,ensure_ascii=False),encoding="utf8")
    run("seat-trial", ["DWGWTAPPLY",path,"Study","CREATE","DWGPVERIFY"], "PLOTNIB_TRIAL_CREATED", active=plan)
    changed = folder/"PlotNib副本"/"Study"/"plan.dwg"
    run("verify-pair", ["DWGCONTEXT","DWGPVERIFY"], "PLOTNIB_SET_VERIFY 2 sheets=5 issues=0", active=changed)
    after = snapshot(changed,2)
    check(after.keys()==before.keys(), "Trial lost drawing handles")
    for h, old in before.items():
        if h not in handles:
            check(after[h]==old, "Unexpected collateral edit to "+h)
        else:
            x,y,k,a = old["placement"]
            check(start.rounded(after[h]["placement"])==start.rounded((x,y+120,k,a)) and
                  after[h]["block"]==old["block"] and after[h]["layer"]==old["layer"], "Wrong placement for "+h)
    check(start.confirm_project(folder,brief,out/"collaborate.html")[0]==hashes and
          all(digest(p)==v for p,v in sidecars.items()), "Master or its review changed during a trial")
    return dict(master=hashes, trial=digest(changed), moved=handles, seatPairs=10,
                windowPairs=len(pairs), unchangedGeometry=len(before)-20, layers=8)


if __name__ == "__main__":
    main()
