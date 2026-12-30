"""Exercise the embedded OfficeDraft module in an isolated stock AutoCAD 2024 console."""
from __future__ import annotations

import argparse
import itertools
import json
import os
from pathlib import Path
import re
import shutil
import subprocess
import sys
import tempfile
import uuid

sys.path.insert(0, str(Path(__file__).resolve().parent))
from make_office import digest, execute, local, require, verification
from core_console import run_console
from layouts import Params, SETBACKS, STOREY_HEIGHTS, WINDOW_WIDTHS, layouts
from pack import ORDER, build
from native_sheet import native_sheet
from geometry_audit import Audit, bounds_file, SAMPLES

HERE = Path(__file__).resolve().parent
ROOT = HERE.parents[1]


def run(folder, command, name, timeout=120):
    log = folder / (name + ".log")
    if Path(command[0]).name.casefold() == "accoreconsole.exe":
        result = run_console(command, log, timeout)
        require(result.returncode == 0, f"Failed {name} ({result.returncode}), see {log}")
        return
    temp = folder / (name + "-temp")
    temp.mkdir()
    with log.open("xb") as out:
        code = subprocess.run(command, cwd=folder, stdin=subprocess.DEVNULL, stdout=out,
            stderr=subprocess.STDOUT, timeout=timeout, env=dict(os.environ, TEMP=str(temp), TMP=str(temp)),
            creationflags=subprocess.CREATE_NO_WINDOW).returncode
    require(code == 0, f"Failed {name} ({code}), see {log}")


def verify(folder, console, name, params, reopen):
    data = json.loads((folder / (name + ".json")).read_bytes())
    sheets = layouts(params)
    require(data["WindowWidth"] == params.window and data["FloorHeight"] == params.storey and
            data["Setback"] == params.setback and data["PlanAxis"] == f"0,0,0|0,{params.setback},0" and
            data["FrontAxis"] == "0,900,0" and data["Matches"] == 6, "Incorrect draft result")
    require(data["Files"] == [key + ".dwg" for key in ORDER], "Unexpected output file names")
    for i, key in enumerate(ORDER):
        sheet, meta = native_sheet(i,sheets[key]), data["Sheets"][i]
        path = folder / name / (key + ".dwg")
        require(meta["File"] == path.name and meta["Sha256"] == digest(path), f"Changed {name}/{key}")
        ids = json.loads((folder / f"{name}-{key}.dwg.json").read_bytes())
        require(len(ids) == len(set(ids)) == meta["EntityCount"] == len(sheet.items) and
                all(re.fullmatch("[1-9A-F][0-9A-F]{0,15}", h) for h in ids), "Bad model handles")
        expect = sheet.describe(ids)
        require(meta["FirstHandle"] == expect["firstHandle"] and meta["EditHandle"] == expect["edit"]["handle"],
                "Wrong window or MOVE reference")
        if reopen:
            # Independent native AutoLISP reader, without this DLL or another extension.
            stage = folder / "reopen" / name / key
            stage.mkdir(parents=True)
            sample = stage / "copy.dwg"
            shutil.copyfile(path, sample)
            execute(console, sample, "read", verification(sheet, ids))
            require(digest(sample) == meta["Sha256"], "Independent read changed the DWG")
    print(f"PASS {name} {data['EntityCount']} entities, six paired windows, first "
          f"#{data['PlanHandle']} and #{data['FrontHandle']}", flush=True)


def check_bounds(folder, prefix="", cases=None):
    report = Audit(bounds_file(folder / (prefix + "bounds.tsv"))).run(cases)
    path = folder / (prefix + "geometry.json")
    with path.open("x", encoding="utf-8") as stream:
        json.dump(report, stream, indent=2)
    require(not report["findings"], "Geometry conflicts in " + str(path))
    stats = report["checked"]
    print("PASS geometry and", stats["labels"], "measured label envelopes including",
          stats["native dimension labels"], "saved dimension labels")


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--acad-root", type=Path, required=True)
    parser.add_argument("--template", type=Path, required=True)
    parser.add_argument("--out-parent", type=Path, default=Path(tempfile.gettempdir()))
    parser.add_argument("--reopen", action="store_true", help="Also reopen all ten outputs in fresh host processes")
    parser.add_argument("--sweep", action="store_true", help="Additionally create all 210 sets (1,050 more DWGs)")
    args = parser.parse_args()
    require(os.name == "nt", "Windows only")
    acad, blank = local(args.acad_root), local(args.template)
    require(blank.is_file() and blank.name.lower() == "acadiso.dwt", "Use the trusted stock metric template")
    console = local(acad / "accoreconsole.exe")
    folder = local(args.out_parent) / ("ofd_" + uuid.uuid4().hex[:12])
    folder.mkdir()
    print("Isolated folder", folder, flush=True)
    seed = folder / "seed.dwg"
    original = digest(blank)
    shutil.copyfile(blank, seed)
    (folder / "seed.marker").write_bytes(b"office-draft-test/1")
    if args.sweep:
        (folder / "sweep.marker").write_bytes(b"all-variants/1")
    geometry, counts = build()
    (folder / "office.bin").write_bytes(geometry)
    print("OfficeData", len(geometry), "bytes", counts, flush=True)
    csc = Path(os.environ["WINDIR"]) / "Microsoft.NET/Framework64/v4.0.30319/csc.exe"
    flags = ["/nologo", "/codepage:65001", "/utf8output", "/optimize+", "/platform:x64",
             "/reference:System.Runtime.Serialization.dll", "/target:library",
             "/resource:office.bin,PlotNib.OfficeData", "/out:OfficeDraftCheck.dll"]
    flags.extend("/reference:" + str(acad / (s + ".dll")) for s in ("acdbmgd", "accoremgd", "acmgd"))
    sources = [ROOT / "src" / (s + ".cs") for s in ("WindowMatching", "WindowEvidence", "OfficeDraft", "OfficeSymbols")]
    run(folder, [csc, *flags, *sources, HERE / "OfficeDraftTests.cs"], "compile")
    # Only the isolated, disposable runner loads the test command. It never installs a bundle.
    script = folder / "run.scr"
    script.write_bytes(('\r\n'.join([
        '(command "_.NETLOAD" (strcat (getvar "DWGPREFIX") "OfficeDraftCheck.dll"))',
        'DWGOFFICETEST', '_.QUIT', '_Yes', ''])).encode("ascii"))
    try:
        run(folder, [console, "/i", seed, "/s", script, "/l", "en-US"], "console", 1200 if args.sweep else 120)
    finally:
        require(digest(blank) == digest(seed) == original, "The host template or its seed copy changed")
    if (folder / "failure.json").exists():
        raise RuntimeError(json.loads((folder / "failure.json").read_bytes()))
    require((folder / "pass.json").is_file(), "Host did not complete the command. Inspect console.log")
    verify(folder, console, "default", Params(), args.reopen)
    verify(folder, console, "variant", Params(2100, 3360, 900), args.reopen)
    check_bounds(folder, "sample-", SAMPLES)
    if args.sweep:
        results = json.loads((folder / "sweep.json").read_bytes())
        cases = list(itertools.product(WINDOW_WIDTHS, STOREY_HEIGHTS, SETBACKS))
        require(len(results) == len(cases) == 210, "Missing sweep variants")
        for i, (result, params) in enumerate(zip(results, cases)):
            require((result["WindowWidth"], result["FloorHeight"], result["Setback"]) == params and
                    result["Matches"] == 6 and len(result["Sheets"]) == len(ORDER), f"Wrong case {i}")
            for meta, slot in zip(result["Sheets"], ORDER):
                dwg = folder / f"case{i:03d}" / f"{slot}.dwg"
                require(meta["File"] == dwg.name and meta["Sha256"] == digest(dwg), f"Sweep hash {i} {slot}")
        print("PASS 210 parameter combinations, 1050 DWG hashes")
        check_bounds(folder)
    print("PASS independent DWG reopens" if args.reopen else "PASS embedded draft verification")


if __name__ == "__main__":
    main()
