"""Exercise DWGAXIS on a reviewed plain-DWG fixture. Never edit the fixture."""
from pathlib import Path
import argparse
import json
import os
import re
import stat
import sys
import tempfile

sys.path.insert(0, str(Path(__file__).resolve().parent))
from host import check, check_bundle, digest, run
from projects import sets


def regular(path, limit):
    info = path.lstat()
    check(stat.S_ISREG(info.st_mode) and not info.st_file_attributes & 1024
          and 0 < info.st_size <= limit, "Expected a regular file of bounded size")
    return path.read_bytes()


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("fixture", type=Path, help="Trusted directory containing axis-link.json and DWGs")
    parser.add_argument("--console", required=True, type=Path)
    parser.add_argument("--delta", type=int, required=True)
    parser.add_argument("--out-parent", type=Path, default=None)
    args = parser.parse_args()
    original = args.fixture.resolve(strict=True)
    file = original / "axis-link.json"
    manifest = regular(file, 512 * 1024)
    link = json.loads(manifest)
    axis = link["axis"]
    check(link["format"] == "plotnib/axis/1" and re.fullmatch("[A-Z0-9]{1,8}", axis)
          and 1 <= len(link["sheets"]) <= 8, "Expected a reviewed axis manifest")
    check(0 < abs(args.delta) <= 32767 and link["minimum"] <= link["at"] + args.delta <= link["maximum"],
          "Use a nonzero, in-range shift")
    job = Path(tempfile.mkdtemp(dir=args.out_parent, prefix="axis-")).resolve()
    print("Logs and test drawings", job, flush=True)
    check(not job.is_relative_to(original), "Use separate input and output directories")
    pin = check_bundle(job)
    os.environ["PLOTNIB_AXIS_TEST_DLL"] = str(job / "PlotNib.dll")
    loader = '(setvar "FILEDIA" 0)\n(command "_.NETLOAD" (getenv "PLOTNIB_AXIS_TEST_DLL"))'
    work = job / "test"
    work.mkdir()
    names = {}
    active = None
    for row in link["sheets"]:
        name = row["file"]
        check(Path(name).name == name and ":" not in name and not (os.path.isreserved(name) if hasattr(os.path, "isreserved") else Path(name).is_reserved())
              and name.lower().endswith(".dwg") and name.lower() not in names, "Unsafe or duplicate drawing name")
        names[name.lower()] = row["sha"]
        with (work / name).open("xb") as out:
            out.write(regular(original / name, 64 * 1024 * 1024))
        check(digest(work / name) == row["sha"], "Input drawing changed")
        if row["members"] and not active:
            active = name
    check(active, "No bound sheet")
    local = work / file.name
    local.write_bytes(manifest)

    def phase(folder, label, commands, marker):
        check(all(digest(f) == h for f, h in pin.items()), "Test bundle changed")
        text = run(args.console, folder / active, label, [*commands, '(princ "\\nAXIS_DONE")(princ)'], loader)
        check(marker in text and "\nAXIS_DONE" in text, "Incomplete command. Inspect " + label + ".log")
        check(all(digest(work / s["file"]) == s["sha"] for s in link["sheets"]), "Input copy modified")

    def outputs(directory):
        return [p for p in directory.iterdir() if p.is_dir() and re.fullmatch(r"Axis-[a-f0-9]{12}", p.name)]

    move = ["DWGAXIS", axis, str(args.delta)]
    stale = json.loads(manifest)
    stale["sheets"][0]["sha"] = "0" * 64
    local.write_text(json.dumps(stale), encoding="utf8")
    phase(work, "missing-source", ["DWGAXCHECK"], "DWGAXCHECK_RESULT blocked")
    missing, = work.glob("AxisReview-*/axis-review.json")
    blocked = json.loads(missing.read_bytes())
    check(blocked["status"] == "blocked" and blocked["sheets"][0]["issue"], "Missing baseline accepted")
    phase(work, "stale", ["DWGAXIS"], "DWGAXIS_REJECTED")
    local.write_bytes(manifest)
    member = next(r["members"][0]["handle"] for r in link["sheets"] if r["members"])
    phase(work, "review", ["DWGAXCHECK", "DWGAXFIND", member], "DWGAXFIND_FOUND #" + member)
    ready, = [p for p in work.glob("AxisReview-*/axis-review.json") if p != missing]
    check(json.loads(ready.read_bytes())["status"] == "ready" and
          "__AXIS_JSON__" not in ready.with_name("index.html").read_text("utf8"), "Report failed")
    check(not list(work.glob("Relink-*")), "Check should not publish drawings")
    phase(work, "zero", ["DWGAXIS", axis, "0"], "DWGAXIS_REJECTED")
    for bound in (link["minimum"] - 1, link["maximum"] + 1):
        offset = bound - link["at"]
        if abs(offset) <= 32767:
            phase(work, "limit" + str(offset), ["DWGAXIS", axis, str(offset)], "DWGAXIS_REJECTED")
    phase(work, "cancel", move + ["CANCEL"], "DWGAXIS_CANCELLED")
    invalid = json.loads(manifest)
    sheet = next(s for s in invalid["sheets"] if s["members"])
    sheet["members"][0]["layer"] += "_WRONG"
    local.write_text(json.dumps(invalid), encoding="utf8")
    phase(work, "wrong-layer", move + ["COPY"], "DWGAXIS_REJECTED")
    local.write_bytes(manifest)
    check(not outputs(work), "Published without confirmation")
    phase(work, "forward", move + ["COPY"], "DWGAXIS_CREATED")
    after, = outputs(work)
    phase(after, "verify", ["DWGPVERIFY"], f"PLOTNIB_SET_VERIFY 2 sheets={len(names)} issues=0")
    phase(after, "reverse", ["DWGAXIS", axis, str(-args.delta), "COPY"], "DWGAXIS_CREATED")
    back, = outputs(after)
    for folder, position in [(after, link["at"] + args.delta), (back, link["at"])]:
        start = json.loads((folder / "axis-start.json").read_bytes())
        end = json.loads((folder / file.name).read_bytes())
        check(end["at"] == position and end["axis"] == axis, "Unexpected axis position")
        check(start == json.loads((folder.parent / file.name).read_bytes()), "Starting bindings changed")
        first, second = sets(folder)
        for stamp, spec in ((first, start), (second, end)):
            check({s["Name"]:s["Sha"] for s in stamp["Sheets"]} == {s["file"]:s["sha"] for s in spec["sheets"]},
                  "Commit and manifest disagree")
        for row, old in zip(end["sheets"], start["sheets"], strict=True):
            check(row["members"] == old["members"] and digest(folder / row["file"]) == row["sha"]
                  and (old["sha"] != row["sha"]) == bool(row["members"]), "Wrong sheet or bindings")
    check(file.read_bytes() == manifest and all(digest(original / s["file"]) == s["sha"] for s in link["sheets"]),
          "Fixture changed")
    print("Passed stale hash, zero, cancellation, forward, verification, reverse and history checks.")


if __name__ == "__main__":
    main()
