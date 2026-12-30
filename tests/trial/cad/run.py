"""Build only the trial command and its dependencies, in an isolated AutoCAD console."""
from __future__ import annotations

import argparse
import json
import os
from pathlib import Path
import shutil
import sys
import uuid

sys.path.insert(0, str(Path(__file__).resolve().parents[2] / "office"))
from make_office import digest, execute, local, require
from pack import ORDER, build
from packed_host import run


HERE = Path(__file__).resolve().parent
ROOT = HERE.parents[2]


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--saved", action="store_true", help="Also test QSAVE in a stock active drawing")
    parser.add_argument("--proxy", type=Path, action="append", default=[],
                        help="Optional trusted anonymous AC1032 proxy fixture, copied before use")
    for key in ("acad-root", "template", "out-parent"):
        parser.add_argument("--" + key, type=Path, required=True)
    args = parser.parse_args()
    acad, blank = local(args.acad_root), local(args.template)
    require(os.name == "nt" and blank.name.lower() == "acadiso.dwt", "Use Windows and the stock acadiso.dwt")
    folder = local(args.out_parent) / ("trial_" + uuid.uuid4().hex[:12])
    folder.mkdir()
    print("Isolated folder", folder, flush=True)
    seed = folder / "seed.dwg"
    original = digest(blank)
    shutil.copyfile(blank, seed)
    proxy_pins = {}
    for index, path in enumerate(args.proxy):
        source = local(path)
        require(source.suffix.lower() == ".dwg" and source.is_file() and source.stat().st_size < 128*1024*1024,
                "Expected a trusted DWG fixture")
        copy = folder / f"proxy-{index:03d}.dwg"
        proxy_pins[copy] = proxy_pins[source] = digest(source)
        shutil.copyfile(source, copy)
        require(digest(copy) == proxy_pins[source], "Changed input during copy")
    (folder / "trial.marker").write_bytes(b"plotnib-trial/1")
    (folder / "office.bin").write_bytes(build()[0])
    csc = Path(os.environ["WINDIR"]) / "Microsoft.NET/Framework64/v4.0.30319/csc.exe"
    files = ("History", "Changes", "Journal", "Ledger", "Proposal", "CadShapes", "EditPlan",
             "WindowEvidence", "WindowMatching", "OfficeDraft", "OfficeSymbols", "TrialDrawing")
    refs = ["/reference:" + str(acad / (s + ".dll")) for s in ("acdbmgd", "accoremgd", "acmgd")]
    run(folder, [csc, "/nologo", "/langversion:5", "/codepage:65001", "/utf8output", "/optimize+",
                 "/platform:x64", "/target:library", "/out:TrialTests.dll", "/reference:System.Xml.Linq.dll",
                 "/reference:System.Runtime.Serialization.dll", "/resource:office.bin,PlotNib.OfficeData",
                 *refs, *(ROOT / "src" / (s + ".cs") for s in files), HERE / "TrialTests.cs"], "compile")
    script = folder / "run.scr"
    script.write_bytes("\r\n".join([
        '(command "_.NETLOAD" (strcat (getvar "DWGPREFIX") "TrialTests.dll"))',
        "DWGTRIALTEST", "_.QUIT", "_Yes", ""]).encode("ascii"))
    try:
        run(folder, [acad / "accoreconsole.exe", "/i", seed, "/s", script, "/l", "en-US"], "host", 240)
    finally:
        require(digest(seed) == digest(blank) == original, "Seed or stock template changed")
        require(all(digest(k) == v for k, v in proxy_pins.items()), "Proxy source or fixture changed")
    failure = folder / "failure.txt"
    if failure.exists():
        raise RuntimeError(failure.read_text("utf-8-sig"))
    result = json.loads((folder / "pass.json").read_bytes())
    for key in ORDER:
        for field, name in (("before", key), ("after", key + "-trial")):
            require(digest(folder / "office" / (name + ".dwg")) == result[key][field], "Unexpected hash")
    print("PASS", len(ORDER), "sources preserved and trial outputs verified")
    print((folder / "events.txt").read_text("utf-8-sig"))
    if args.saved:
        console = acad / "accoreconsole.exe"
        pins = {}
        for name, source in (("saved-office", folder / "office/plan.dwg"), ("saved-stock", seed)):
            target = folder / (name + ".dwg")
            before = digest(source)
            shutil.copyfile(source, target)
            execute(console, target, name, [
                '(command "_.LINE" "_non" (list 201.0 231.0) "_non" (list 302.0 301.0) "")',
                "_.QSAVE",
            ])
            pins[target] = digest(target)
            require(before == digest(source) != pins[target], "QSAVE did not affect only the copy")
        extra = folder / "read-saved.scr"
        extra.write_bytes(script.read_bytes().replace(b"DWGTRIALTEST", b"DWGTRIALSAVED"))
        run(folder, [console, "/i", seed, "/s", extra, "/l", "en-US"], "read-saved", 180)
        if failure.exists():
            raise RuntimeError(failure.read_text("utf-8-sig"))
        require((folder / "saved.pass").is_file() and digest(seed) == original and
                all(digest(k) == v for k, v in pins.items()), "QSAVE input was modified")
        print("PASS independent QSAVE and trial edits for stock and generated drawings")


if __name__ == "__main__":
    main()
