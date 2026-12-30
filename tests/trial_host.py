"""Exercise multi-sheet trials in a new, disposable DWGOFFICE project only.

Uses the manifest-checked local build and a stock metric template. No GUI, installation,
production DWGs, or model credentials. The optional browser test uses Node and Playwright.
"""
import argparse
import json
import os
import subprocess
import sys
import tempfile
from pathlib import Path

HERE = Path(__file__).resolve().parent
sys.path.insert(0, str(HERE))
import host
import office_start as start
from host import check, chain, digest
from office_workflow import KEYS, generated, check_line
from projects import sets, snapshot


def main():
    ap = argparse.ArgumentParser(description=__doc__)
    ap.add_argument("--acad-root", type=Path, required=True)
    ap.add_argument("--template", type=Path, required=True)
    ap.add_argument("--brief", type=Path, default=HERE/"brief/office-manual.json")
    ap.add_argument("--out-parent", type=Path, required=True)
    ap.add_argument("--browser", action="store_true",
                    help="Use a Playwright download from the actual CAD template for the success path")
    args = ap.parse_args()
    console, template, brief, parent = (start.local(p) for p in (
        args.acad_root/"accoreconsole.exe", args.template, args.brief, args.out_parent))
    check(os.name == "nt" and parent.is_dir() and template.name.lower() == "acadiso.dwt", "Use a local metric test setup")
    root = Path(tempfile.mkdtemp(prefix="dt-trial-", dir=parent))
    print("Trial test", root, flush=True)
    master = root/"project"
    m, models, src = generated(root, console, template, brief, master)
    pinned = host.check_bundle(root)
    os.environ["PLOTNIB_TEST_OFFICE_DLL"] = str(root/"PlotNib.dll")
    branch_root = master/"PlotNib副本"
    trial = branch_root/"Study"
    shots = []
    baseline = {k+".dwg": m["sheets"][k]["sha256"] for k in KEYS}
    stamp = sets(master)[0]["id"]
    sidecars = {f: digest(f) for f in master.iterdir() if f.suffix in {".html", ".json"}}

    def run(folder, key, phase, steps, expected):
        check(all(digest(f) == sha for f, sha in pinned.items()), "Pinned module or page changed")
        out = host.run(console, folder/(key+".dwg"), phase,
                       [*steps, '(princ "\\nDT_TRIAL_FINISHED")'], loader=start.LOADER)
        for s in [*expected, "DT_TRIAL_FINISHED"]:
            check(s in out, f"Missing {s} during {phase}\n{out[-1850:]}")
        shots.append(phase)
        print("PASS", phase, flush=True)
        return out

    def intact():
        check(len(sets(master)) == 1 and sets(master)[0]["id"] == stamp, "Trial moved the master commit")
        check(all(digest(master/n) == sha and len(chain(master/n)) == 1 for n, sha in baseline.items()),
              "Trial changed a master drawing or created master save history")
        check(all(digest(f) == sha for f, sha in sidecars.items()), "Original review or brief changed")

    def trees():
        return sorted(f.name for f in branch_root.glob("*") if f.is_dir() and not f.name.startswith(".dt-"))

    # Select only two sheet names. Verify a real manually confirmed cross-view link is inherited.
    pair = m["pairs"][0]
    axes = ["front.dwg", "L1-SOUTH", m["axes"]["plan"], m["axes"]["front"]]
    run(master, "plan", "baseline", ["DWGWTSCAN", "ALL", "DWGWINLINK", *axes, pair["plan"], pair["front"], "LINK",
        "DWGWTBASE", "plan.dwg|front.dwg", "DWGCONTEXT"],
        ["PLOTNIB_TRIAL_SCAN p0001 sheets=5 compatible=5", "PLOTNIB_WINDOW_LINK 1 ",
         "PLOTNIB_TRIAL_BASE ", "PLOTNIB_CONTEXT"])
    run(master, "front", "front-before", ["DWGCONTEXT"], ["PLOTNIB_CONTEXT"])
    base, = (master/".plotnib/project/tasks").glob("trial-base-p0001-*.json")
    data = json.loads(base.read_bytes())
    check(data == {"format": "plotnib/trial-base/1", "code": "p0001", "project": stamp,
                   "drawings": [{"sheet": n, "base": baseline[n]} for n in ("plan.dwg", "front.dwg")]},
          "Export is not restricted to selected sheet names and hashes")
    # Deliberately keep the linked window unchanged. Work on a different
    # window and place two diagnostic symbols outside the teaching footprint.
    window = m["pairs"][1]["plan"]
    old = {}
    proposals = {}
    for key in ("plan", "front"):
        sheet = master/(key+".dwg")
        old[key] = snapshot(sheet, 1)
        model = models[key]
        expected = start.expected_shape(model.items[model.edit["index"]])
        handle, = [h for h, row in old[key].items() if start.observed_shape(row) == expected]
        edit = m["sheets"][key]["edit"] = {**model.edit, "handle": handle}
        ops = [{"op": "move", "handle": handle, "by": edit["delta"][:2]}]
        if key == "plan":
            ops.insert(0, {"op": "copy", "handle": handle, "by": [50, 50]})
            symbol = old[key][window]
            check(symbol["type"] == "INSERT" and symbol["block"] == "C1", "Fixture is missing the static window")
            ops.extend([{"op": "copy", "handle": window, "by": [0, -4000]},
                        {"op": "move", "handle": window, "by": [25, 0]},
                        {"op": "insert", "layer": symbol["layer"], "block": symbol["block"],
                         "at": [-5000, -4000], "scale": 0.5, "rotation": 90}])
        proposals[key] = {"format": "plotnib/1", "base": baseline[sheet.name], "title": "局部试改 "+key, "operations": ops}
    intact()

    def package(name, invalid):
        command = [sys.executable, "-I", "-B", "-X", "utf8", str(host.ROOT/"tools/trial/trial.py"),
                   "make", "--base", str(base), "--title", "两图调整"]
        for key, proposal in proposals.items():
            payload = json.loads(json.dumps(proposal))
            if invalid and key == "front":
                check("FFFFFE" not in old[key], "Test handle actually exists")
                payload["operations"][0]["handle"] = "FFFFFE"
            path = root/f"{name}-{key}.json"
            path.write_text(json.dumps(payload, ensure_ascii=False), encoding="utf-8")
            command.extend(["--drawing", key+".dwg", str(path)])
        content = subprocess.check_output(command, timeout=30)
        check(json.loads(content)["project"] == stamp, "Wrong trial base")
        path = root/(name+".json")
        path.write_bytes(content)
        return str(path)

    good, bad = package("two", False), package("missing", True)
    if args.browser:
        subprocess.run(["node", str(HERE/"trial-page.cjs"), str(root/"collaborate.html"), str(root), str(root)],
                       check=True, timeout=200)
        packed, = root.glob("trial-page-*/packed-1440.json")
        check(json.loads(packed.read_bytes()) == json.loads(Path(good).read_bytes()),
              "Browser download differs from the independently packaged CLI plan")
        good = str(packed)
    run(master, "plan", "cancel", ["DWGWTAPPLY", good, "Cancelled", "NO"], ["PLOTNIB_TRIAL_CANCELLED"])
    check(not trees(), "Cancelled trial visible")
    intact()
    run(master, "plan", "atomic-failure", ["DWGWTAPPLY", bad, "Aborted", "CREATE", "DWGPVERIFY"],
        ["PLOTNIB_TRIAL_REJECTED", "front.dwg", "PLOTNIB_SET_VERIFY 1 sheets=5 issues=0"])
    check(not trees() and not (branch_root/"Aborted").exists(), "Partial trial published")
    incomplete, = branch_root.glob(".dt-*")
    check(len(chain(incomplete/"plan.dwg")) == 2 and len(chain(incomplete/"front.dwg")) == 1 and
          len(sets(incomplete)) == 1, "Failure must occur after the first sheet, before publishing the second")
    intact()
    run(master, "plan", "two-sheets", ["DWGWTAPPLY", good, "Study", "CREATE", "DWGPVERIFY"],
        ["PLOTNIB_TRIAL_CREATED", "PLOTNIB_SET_VERIFY 1 sheets=5 issues=0"])
    check(trees() == ["Study"], "Expected a single published trial")
    intact()
    first, tip = sets(trial)
    check(first["Origin"] == stamp == tip["Origin"] and tip["Note"] == "两图调整" and
          {m["Name"]: m["Sha"] for m in first["Sheets"]} == baseline, "Wrong worktree origins")
    trial_hashes = {n: digest(trial/n) for n in baseline}
    for name, sha in trial_hashes.items():
        edited = name in ("plan.dwg", "front.dwg")
        records = chain(trial/name)
        check(edited == (sha != baseline[name]) and len(records) == (2 if edited else 1), "Unexpected trial changes")
        if edited:
            check(records[-1]["Action"] == "AI 协作" and records[-1]["Journal"] and
                  records[-1]["Note"] == proposals[Path(name).stem]["title"], "Missing AI provenance")
    def check_plan(current):
        base = old["plan"]
        line = m["sheets"]["plan"]["edit"]["handle"]
        check(all(row == current.get(i) for i, row in base.items() if i not in (line, window)),
              "Unrelated objects changed")
        extra = current.keys()-base.keys()
        check(len(current) == len(base)+3 and len(extra) == 3, "Wrong number of new entities")
        copied_line, = [current[i] for i in extra if current[i]["type"] == "LINE"]
        check(copied_line["parts"][0][1:] == [v+50 for v in base[line]["parts"][0][1:]],
              "Line copied after move")
        symbol = base[window]
        def symbol_parts(transform):
            return [[0, *[z for x, y in zip(p[1::2], p[2::2]) for z in transform(x, y)]]
                    for p in symbol["parts"]]
        def geometry(row):
            check(row["type"] == "INSERT" and row["block"] == symbol["block"] and
                  row["layer"] == symbol["layer"] and not row["partial"], "Window type or layer changed")
            return tuple(tuple(round(v, 6) for v in p) for p in row["parts"])
        def expected(transform):
            return geometry({**symbol, "parts": symbol_parts(transform)})
        check(geometry(current[window]) == expected(lambda x, y: (x+25, y)), "Source window shift is wrong")
        ox, oy = start.observed_shape(symbol)[2][1:]
        inserted = expected(lambda x, y: (-5000-(y-oy)*.5, -4000+(x-ox)*.5))
        wanted = {expected(lambda x, y: (x, y-4000)), inserted}
        check({geometry(current[i]) for i in extra if current[i]["type"] != "LINE"} == wanted,
              "Copied or newly inserted window changed its definition, scale, rotation or base point")
        if args.browser:
            preview, = json.loads((packed.parent/"insert-preview.json").read_bytes())
            check(geometry({**symbol, "parts": preview}) == inserted, "Web and CAD block coordinates differ")
        return extra

    for key in ("plan", "front"):
        run(trial, key, "verify-"+key, ["DWGCONTEXT", "DWGPVERIFY"],
            ["PLOTNIB_CONTEXT", "PLOTNIB_SET_VERIFY 2 sheets=5 issues=0", "links=1 stale=1 inherited=1"])
        sheet = trial/(key+".dwg")
        check_line(sheet, m["sheets"][key], 1)
        current = snapshot(sheet, 2)
        h = m["sheets"][key]["edit"]["handle"]
        if key == "plan":
            trial_added = check_plan(current)
        else:
            check(current.keys() == old[key].keys() and all(row == current.get(i) for i, row in old[key].items()
                  if i != h), "Unexpected front changes after reopen")
    run(master, "plan", "occupied", ["DWGWTAPPLY", good, "Study", "CREATE"], ["PLOTNIB_TRIAL_REJECTED"])
    intact()
    # An explicit simulated user accepts one drawing only. Check new object identity survives.
    run(master, "plan", "accept-plan", ["DWGWTMERGE", "1", "ALL", "APPLY", "DWGCOMMIT", "accept-plan",
        "DWGCONTEXT", "DWGPCOMMIT", "accept-one", "DWGPVERIFY"],
        ["PLOTNIB_REVIEW 5 ready=5 conflict=0 blocked=0", "PLOTNIB_CONTEXT",
         "PLOTNIB_PROJECT p0002 sheets=5 changed=1", "PLOTNIB_SET_VERIFY 2 sheets=5 issues=0"])
    check_line(master/"plan.dwg", m["sheets"]["plan"], 1)
    saved = chain(master/"plan.dwg")[-1]
    source = chain(trial/"plan.dwg")[-1]
    plan_tip = next(s for s in tip["Sheets"] if s["Name"] == "plan.dwg")
    check(saved["Worktree"].endswith(":"+plan_tip["Id"]), "Received copy has the wrong worktree source")
    master_added = check_plan(snapshot(master/"plan.dwg", 2))
    def identities(record, added):
        links = dict(link.split(":") for link in record["Links"])
        check(added.issubset(links.keys()) and len({links[k] for k in added}) == 3,
              "History lacks distinct identities for added entities")
        return {links[k] for k in added}
    check(identities(saved, master_added) == identities(source, trial_added), "Received copies lost identity")
    run(master, "plan", "stale", ["DWGWTAPPLY", good, "DWGWTMERGE", "1"],
        ["PLOTNIB_TRIAL_REJECTED", "PLOTNIB_TREE_CURRENT"])
    check(trees() == ["Study"] and len(sets(master)) == 2 and len(chain(master/"plan.dwg")) == 2,
          "Reaccept or stale trial published")
    check(all(digest(master/n) == sha for n, sha in baseline.items() if n != "plan.dwg") and
          all(digest(trial/n) == sha for n, sha in trial_hashes.items()) and
          all(digest(src/n) == sha for n, sha in baseline.items()), "Unapproved or original drawing altered")
    result = {"status": "passed", "phases": shots, "project": stamp, "trial": tip["id"],
              "input": "browser and CLI" if args.browser else "CLI", "trialFileSha256": digest(Path(good)),
              "blockOperations": ["copy", "move", "insert-rotated-scaled"], "verifiedNewIdentities": 3,
              "trialChanged": ["plan.dwg", "front.dwg"], "accepted": ["plan.dwg"],
              "refused": ["cancelled", "missing-target-in-second-sheet", "occupied-name", "stale-project"],
              "build": digest(root/"PlotNib.dll")}
    (root/"trial-result.json").write_text(json.dumps(result, indent=2)+"\n", encoding="utf-8")
    print("PASS complete multi-drawing trial and selective reception", flush=True)


if __name__ == "__main__":
    main()
