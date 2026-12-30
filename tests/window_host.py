"""End-to-end window workflow on disposable drawings, with no installed plug-in required.

Pass --template to generate the fixtures from a stock acadiso.dwt. Alternatively,
--fixtures can point at a trusted local set produced by matching/make_fixtures.py.
No user input becomes an executable AutoLISP expression.
"""
import argparse
import json
import os
from pathlib import Path
import re
import shutil
import sys
import tempfile
from uuid import uuid4

HERE = Path(__file__).resolve().parent
sys.path.insert(0, str(HERE))
sys.path.insert(0, str(HERE / "matching"))
import host
import make_fixtures as fixtures
from host import check, digest

def reports(folder):
    by_mode = {}
    for f in sorted((folder / ".plotnib/project/reviews").glob("windows-*.json")):
        check(f.stem.endswith(digest(f)[:16]), "Unverified report filename")
        d = json.loads(f.read_bytes())
        check(d["ReadOnly"] is True and d["Format"] == "plotnib/window-review/1", "Wrong report type")
        by_mode.setdefault((d["Mode"], d["Code"]), []).append(d)
    return by_mode

def verify_pages(folder):
    right = folder / ".plotnib/project/reviews"
    docs = []
    for h in right.glob("windows-*.html"):
        check(h.stem.endswith(digest(h)[:16]), "Unverified HTML filename")
        page = h.read_text(encoding="utf8")
        data = json.loads(page.split('id="dwg-session">', 1)[1].split("</script>", 1)[0])
        pin = re.search(r'<meta name="dwg-report-sha256" content="([0-9a-f]{64})">',page)
        check(pin and any(digest(f)==pin[1] and json.loads(f.read_bytes())==data for f in right.glob("windows-*.json")),
              "HTML scope lost its exact exported JSON baseline")
        check("new WindowReviewPage(" in page and "default-src 'none'" in page, "Viewer missing")
        docs.append(data)
    files = list(right.glob("windows-*.json"))
    check(files and len(docs) == len(files), "Mismatched HTML / JSON counts")
    for f in files:
        check(json.loads(f.read_bytes()) in docs, "Missing HTML with matching JSON")

def main():
    p = argparse.ArgumentParser(description=__doc__)
    p.add_argument("--acad-root", type=Path, required=True)
    group = p.add_mutually_exclusive_group(required=True)
    group.add_argument("--template", type=Path)
    group.add_argument("--fixtures", type=Path)
    p.add_argument("--out-parent", type=Path, default=Path(tempfile.gettempdir()))
    args = p.parse_args()
    check(os.name == "nt", "Windows required")
    exe = fixtures.local(args.acad_root / "accoreconsole.exe")
    root = fixtures.local(args.out_parent) / ("dt-review-" + uuid4().hex[:9])
    root.mkdir()
    print("Isolated trial", root, flush=True)
    if args.template:
        template = fixtures.local(args.template)
        check(template.name.lower() == "acadiso.dwt", "Use a stock acadiso.dwt")
        src = root / "fixtures"
        src.mkdir()
        fixtures.generate(exe, template, src)
    else:
        src = fixtures.local(args.fixtures)
    manifest = json.loads((src / "fixtures.json").read_bytes())
    check(manifest["units"] == "mm", "Expected metric fixtures")
    drawings = manifest["samples"]
    hp, hf = (drawings["base/" + n]["firstHandle"] for n in ("plan", "front"))
    check(all(re.fullmatch("[1-9A-F][A-F0-9]{0,15}", x) for x in (hp, hf)), "Invalid handles")
    build = host.ROOT / "build"
    checksums = (build / "bundle.sha256").read_text(encoding="utf-8-sig").splitlines()
    assets = [host.DLL, host.MODULES/"collaborate.html"]
    for r in assets:
        check(digest(build / "PlotNib.bundle" / r).upper() + "  " + str(r) in checksums, "Run build.ps1 first")
    host.LOAD = '(command "_.NETLOAD" (strcat (getvar "DWGPREFIX") "PlotNib.dll"))'
    def run(d, name, script, required, sheet="plan"):
        for rel in assets:
            file = d / rel.name
            original = build / "PlotNib.bundle" / rel
            if not file.exists():
                shutil.copyfile(original, file)
            check(digest(file) == digest(original), "Local build mismatch")
        output = host.run(exe, d/(sheet+".dwg"), name, script + ['(princ "\\nWINDOW_FINISH")'])
        for line in [*required, "WINDOW_FINISH"]:
            check(line in output, f"Missing {line!r} in {d / (name + '.log')}\n{output[-1550:]}")
        print("PASS", name, flush=True)
        return output

    def copy(key):
        d = root / key
        d.mkdir()
        for n in ("plan", "front"):
            f = src / key / (n + ".dwg")
            check(digest(f) == drawings[key+"/"+n]["sha256"], "Fixture content changed")
            shutil.copyfile(f, d / f.name)
        return d
    def unchanged(d, key):
        for n in ("plan", "front"):
            check(digest(d/(n+".dwg")) == drawings[key+"/"+n]["sha256"], "Read-only command changed a DWG")
    first = copy("base")
    init = ["DWGPINIT", "ALL", "CREATE"]
    arg = ["front.dwg", "L1-SOUTH", "0,0,0", "10000,900,0"]
    preview = ["DWGWINREVIEW", *arg]
    link = ["DWGWINLINK", *arg, hp, hf]
    run(first, "review-and-decline", [*init, "DWGWINSCAN", *preview, *link, "CANCEL", "DWGWINCHECK", "DWGPVERIFY"],
        ["PLOTNIB_WINDOW_SCAN total=2 measured=2 proxy=0", "PLOTNIB_WINDOW_SUGGEST rows=2 exact=2",
         "PLOTNIB_WINDOW_CHECK total=0", "links=0 stale=0"])
    unchanged(first, "base")
    pre = reports(first)["suggestions", "p0001"][0]
    check([r["Status"] for r in pre["Rows"]] == ["exact", "exact"] and not pre["LinkHead"], "Unexpected preview")
    check(not (first/".plotnib/project/links.head").exists(), "Declined confirmation was stored")
    run(first, "confirm-and-branch", [*link, "LINK", "DWGWINCHECK", "DWGWTNEW", "1", "Study", "DWGPVERIFY"],
        ["PLOTNIB_WINDOW_LINK 1 ", "PLOTNIB_WINDOW_CHECK total=1 current=1", "PLOTNIB_TREE p0001",
         "links=1 stale=0 inherited=0"])
    unchanged(first, "base")
    branch = first / "PlotNib副本" / "Study"
    run(branch, "check-inherited", ["DWGWINCHECK", "DWGPVERIFY", "DWGWINUNLINK", "1", "UNLINK", "DWGWINCHECK", "DWGPVERIFY"],
        ["PLOTNIB_WINDOW_CHECK total=1 current=1", "links=1 stale=0 inherited=1",
         "PLOTNIB_WINDOW_UNLINK 1", "PLOTNIB_WINDOW_CHECK total=0", "links=0 stale=0 inherited=0"])
    inherited = next(d for d in reports(branch)["links", "p0001"] if d["Rows"])["Rows"][0]
    check(inherited["Inherited"] and inherited["SourceHeadId"], "Missing link provenance")
    unchanged(branch, "base")
    verify_pages(branch)
    run(first, "master-unchanged", ["DWGWINCHECK","DWGPVERIFY"],["PLOTNIB_WINDOW_CHECK total=1 current=1","links=1 stale=0 inherited=0"])
    unchanged(first, "base")
    # Real, separate saves. The two endpoints come from non-uniformly scaled blocks.
    for sheet,width in (("plan",1800),("front",1700)):
        run(first,"edit-"+sheet,['(setq winok T)',*fixtures.widen(sheet, width),
            '(if winok (princ "\\nSCALE_OK"))',"DWGCOMMIT","edit-"+sheet],["SCALE_OK","PLOTNIB_COMMIT 2"],sheet)
    run(first, "audit-and-commit", ["DWGWINCHECK", "DWGPCOMMIT", "two-widths", "DWGWINCHECK", *preview,"DWGPVERIFY"],
        ["PLOTNIB_WINDOW_CHECK total=1 current=0 drift=0 conflict=0 stale=1",
         "PLOTNIB_PROJECT p0002 sheets=2 changed=2", "PLOTNIB_WINDOW_CHECK total=1 current=0 drift=0 conflict=1 stale=1",
         "PLOTNIB_SET_VERIFY 2 sheets=2 issues=0", "links=1 stale=1"])
    rep = reports(first)
    row = rep["links","p0002"][0]["Rows"][0]
    check(row["Status"]=="conflict" and row["Stale"],"Diverging widths not detected")
    check([round(row[k]["Right"]-row[k]["Left"]) for k in ("OldPlan","OldFront","Plan","Front")] ==
          [1500,1500,1800,1700], "Incorrect measured width")
    check({r["Status"] for r in rep["suggestions","p0002"][0]["Rows"]}=={"exact","review"},"Missing deviation")
    # Remake the plan insert in place, preserving all visible geometry but changing identity.
    # The old association must not transfer to the identical replacement until approved.
    remake = [f'(setq winold (handent "{hp}") winrec (entget winold))',
              '(setq winnew (entmake (list (assoc 0 winrec) (assoc 8 winrec) (assoc 2 winrec) '
              '(assoc 10 winrec) (assoc 41 winrec) (assoc 42 winrec) (assoc 43 winrec) (assoc 50 winrec))))',
              '(if (and winnew (/= (entlast) winold) (entdel winold)) '
              '(princ (strcat "\\nWINDOW_REBUILT " (cdr (assoc 5 (entget (entlast)))))))']
    log=run(first,"rebuild-in-place",[*remake,"DWGCOMMIT","rebuild","DWGPCOMMIT","replaced","DWGWINCHECK","DWGPVERIFY"],
        ["PLOTNIB_PROJECT p0003 sheets=2 changed=1","links=1 stale=1"])
    hit=re.search(r"^WINDOW_REBUILT ([1-9A-F][0-9A-F]{0,15})\b",log,re.M)
    check(hit and hit[1]!=hp, "Replacement handle not found")
    new=hit[1]
    missing=reports(first)["links","p0003"][0]["Rows"][0]
    check(missing["Status"]=="missing" and missing["PlanHandle"]==hp and not missing["Plan"],"Rebuild inferred as identity")
    old_hashes=[digest(first / (s + ".dwg")) for s in ("plan","front")]
    relink=["DWGWINRELINK","1","KEEP",new,hf]
    run(first,"relink",[*relink,"CANCEL","DWGPVERIFY",*relink,"RELINK","DWGWINCHECK","DWGPVERIFY",
        "DWGWTNEW","3","Verify"],["links=1 stale=1","PLOTNIB_WINDOW_RELINK 2 ",
        "PLOTNIB_WINDOW_CHECK total=1 current=0 drift=1 conflict=0 stale=0","links=1 stale=0","PLOTNIB_TREE p0003"])
    check([digest(first/(s+".dwg")) for s in ("plan","front")]==old_hashes,"Reconfirm modified a drawing")
    events=sorted((first/".plotnib/project/links").glob("*.json"))
    check(len(events)==2 and json.loads(events[-1].read_bytes())["Target"]==digest(events[0]),
          "Reconfirmation must publish exactly one event")
    check(any(r["PlanHandle"]==new and r["FrontHandle"]==hf and r["Status"]=="drift"
          for doc in reports(first)["links","p0003"] for r in doc["Rows"]),"Missing new association")
    late=first/"PlotNib副本"/"Verify"
    run(late,"new-branch",["DWGWINCHECK","DWGPVERIFY"],["PLOTNIB_WINDOW_CHECK total=1 current=0 drift=1",
        "links=1 stale=0 inherited=1"])
    check(reports(late)["links","p0001"][0]["Rows"][0]["PlanHandle"]==new,"Branch inherited stale handle")
    verify_pages(late)
    verify_pages(first)
    duplicate = copy("duplicate")
    run(duplicate,"duplicate-review", [*init,*preview,"DWGPVERIFY"],["PLOTNIB_WINDOW_SUGGEST rows=4 exact=1","ambiguous=3","links=0 stale=0"])
    rows=reports(duplicate)["suggestions","p0001"][0]["Rows"]
    check(sum(r["Status"]=="ambiguous" for r in rows)==3,"Expected three ambiguous endpoints")
    check(all(not (r["Plan"] and r["Front"]) for r in rows if r["Status"]=="ambiguous"),"Ambiguous rows silently paired")
    verify_pages(duplicate)
    unchanged(duplicate,"duplicate")
    unchanged(src/"base","base")
    print("PASS preview, link, branch isolation, stale version, width conflict, same-location rebuild, relink and ambiguity")
if __name__=="__main__":
    main()
