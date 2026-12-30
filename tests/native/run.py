"""Exercise PlotNib's professional-object safeguards in an isolated AutoCAD 2024 console."""
from __future__ import annotations

import argparse
import json
import os
from pathlib import Path
import shutil
import sys
import uuid

HERE = Path(__file__).resolve().parent
ROOT = HERE.parents[1]
sys.path.insert(0, str(HERE.parent / "office"))
from make_office import digest, local, require
from packed_host import run


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    for option in ("acad-root", "template", "out-parent"):
        parser.add_argument("--" + option, type=Path, required=True)
    parser.add_argument("--proxy", type=Path, action="append", default=[],
                        help="Trusted AC1032 metric DWG with visible proxy entities in model space")
    parser.add_argument("--plain", type=Path, action="append", default=[],
                        help="Trusted simple control DWG with fully visible non-proxy entities")
    parser.add_argument("--keep-views", action="store_true", help="Keep each original projection as JSON")
    parser.add_argument("--reopen", action="store_true", help="Save nested fixtures separately then reopen and verify")
    args = parser.parse_args()
    acad, blank = local(args.acad_root), local(args.template)
    require(os.name == "nt" and blank.name.lower() == "acadiso.dwt", "Use Windows and the stock acadiso.dwt")
    parent = local(args.out_parent)
    folder = parent / ("native_" + uuid.uuid4().hex[:12])
    folder.mkdir()
    print("Isolated folder", folder, flush=True)
    pins = {}

    def copy(source, name):
        path = local(source)
        require(path.is_file() and 6 < path.stat().st_size <= 128*1024*1024 and
                (path == blank or path.suffix.lower() == ".dwg"), "Use a trusted DWG fixture")
        target = folder / (name + ".dwg")
        pins[path] = pins[target] = digest(path)
        shutil.copyfile(path, target)
        require(digest(target) == pins[path], "Fixture changed during copy")
        return target

    seed = copy(blank, "seed")
    fixtures = {}
    for kind in ("proxy", "plain"):
        for index, source in enumerate(getattr(args, kind)):
            f = copy(source, f"{kind}-{index:03d}")
            fixtures[f.name] = pins[f]
    (folder / "native.marker").write_bytes(b"plotnib-native/1")
    if args.keep_views:
        (folder / "export.marker").write_bytes(b"views")
    if args.reopen:
        (folder / "nested").mkdir()
    csc = Path(os.environ["WINDIR"]) / "Microsoft.NET/Framework64/v4.0.30319/csc.exe"
    files = ("History", "Changes", "Journal", "Ledger", "Proposal", "CadShapes", "EditPlan",
             "WindowEvidence", "WindowMatching", "OfficeDraft", "OfficeSymbols", "TrialDrawing", "Context")
    refs = ["/reference:" + str(acad / (s + ".dll")) for s in ("acdbmgd", "accoremgd", "acmgd")]
    run(folder, [csc, "/nologo", "/langversion:5", "/codepage:65001", "/utf8output", "/optimize+",
                 "/platform:x64", "/target:library", "/out:NativeChecks.dll", "/reference:System.Xml.Linq.dll",
                 "/reference:System.Runtime.Serialization.dll", *refs,
                 *(ROOT / "src" / (s + ".cs") for s in files), HERE / "NativeChecks.cs"], "compile")
    script = folder / "run.scr"
    script.write_bytes("\r\n".join([
        '(command "_.NETLOAD" (strcat (getvar "DWGPREFIX") "NativeChecks.dll"))',
        "DWGNATIVECHECK", "_.QUIT", "_Yes", ""]).encode("ascii"))
    try:
        run(folder, [acad / "accoreconsole.exe", "/i", seed, "/s", script, "/l", "en-US"], "host", 240)
    finally:
        require(all(digest(k) == v for k, v in pins.items()), "Source or fixture changed")
    failure = folder / "failure.txt"
    if failure.exists():
        raise RuntimeError(failure.read_text("utf-8-sig"))
    checks = json.loads((folder / "pass.json").read_bytes())
    require(sorted(p.name for p in folder.glob("*.dwg")) == sorted([seed.name, *fixtures]) and
            [x["file"] for x in checks["drawings"]] == sorted(fixtures), "Unexpected input or output")
    reopened = sorted(p.name for p in (folder / "nested").glob("*.dwg"))
    require(reopened == sorted(name for name in fixtures if args.reopen and name.startswith("proxy-")),
            "Unexpected nested DWG outputs")
    for item in checks["drawings"]:
        name = item["file"]
        item["sha256"] = fixtures[name]
        if args.keep_views:
            view = json.loads((folder / (name + ".json")).read_bytes())
            require(view["name"] == name and view["sha"] == fixtures[name] and
                    len(view["rows"]) == item["rows"], "Projection does not match drawing")
        print(name, item["rows"], "objects", item["guarded"], "protected", item["labels"])
    report = dict(checks, host="AutoCAD 2024 Core Console", unchanged=True, reopenedNested=len(reopened))
    (folder / "summary.json").write_text(json.dumps(report, indent=2) + "\n", encoding="utf8")
    print("PASS", checks["assertions"], "assertions,", checks["rejections"], "denied edits and trial outputs.")
    if not args.proxy:
        print("No real proxy sample supplied. Only synthetic checks and any plain controls ran.")


if __name__ == "__main__":
    main()
