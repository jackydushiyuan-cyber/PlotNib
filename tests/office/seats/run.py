"""Exercise read-only furniture selection in a new AutoCAD Core Console process."""
from pathlib import Path
import argparse
import hashlib
import os
import shutil
import subprocess
import sys
import uuid

sys.path.insert(0, str(Path(__file__).resolve().parents[3] / "tools"))
from core_console import run_console

def digest(path):
    return hashlib.sha256(path.read_bytes()).hexdigest()

def require(ok, message):
    if not ok:
        raise RuntimeError(message)

def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--acad-root", type=Path, required=True)
    parser.add_argument("--template", type=Path, required=True)
    parser.add_argument("--source", type=Path, required=True)
    parser.add_argument("--candidate", type=Path)
    parser.add_argument("--data", type=Path, required=True)
    parser.add_argument("--work", type=Path, required=True)
    parser.add_argument("--library", type=Path)
    parser.add_argument("--sha")
    parser.add_argument("--desk", nargs=2)
    parser.add_argument("--chair", nargs=2)
    args = parser.parse_args()
    require(args.template.name.lower()=="acadiso.dwt", "Expected a stock metric template")
    require(args.source.is_dir() and args.work.is_dir() and args.data.is_file(), "Missing input")
    work = args.work.resolve() / ("seat-" + uuid.uuid4().hex[:9])
    work.mkdir()
    print("Isolated folder", work, flush=True)
    seed = work / "seed.dwg"
    saved = digest(args.template)
    shutil.copyfile(args.template, seed)
    (work / "seat.marker").write_text("seat-test/1", encoding="ascii")
    if args.library:
        require(args.desk and args.chair and args.sha and digest(args.library)==args.sha, "Check library identity")
        shutil.copyfile(args.library, work / "library.dwg")
        require(digest(work / "library.dwg")==args.sha, "Library changed during copy")
        (work / "selected.txt").write_text('\n'.join(args.desk+args.chair), encoding="utf-8")
    here = Path(__file__).resolve().parent
    names = ("History", "Changes", "Journal", "Ledger", "Proposal", "CadShapes", "EditPlan",
             "WindowEvidence", "WindowMatching", "OfficeDraft", "OfficeSymbols", "TrialDrawing", "Project",
             "ProjectRestore", "ObjectLinks", "InheritedLinks", "Worktrees")
    compiler = Path(os.environ["WINDIR"]) / "Microsoft.NET/Framework64/v4.0.30319/csc.exe"
    refs = ["/reference:" + str(args.acad_root.resolve() / (s + ".dll")) for s in ("acdbmgd", "accoremgd", "acmgd")]
    subprocess.run([compiler, "/nologo", "/langversion:5", "/codepage:65001", "/utf8output", "/optimize+",
        "/platform:x64", "/target:library", "/out:SeatTests.dll", "/reference:System.Xml.Linq.dll",
        "/reference:System.Runtime.Serialization.dll", f"/resource:{args.data.resolve()},PlotNib.OfficeData",
        *refs, *(args.source.resolve() / (n + ".cs") for n in names),
        (args.candidate or args.source / "OfficeFurniture.cs").resolve(), here / "SeatTests.cs"], check=True, cwd=work)
    script = work / "run.scr"
    script.write_bytes("\r\n".join([
        '(command "_.NETLOAD" (strcat (getvar "DWGPREFIX") "SeatTests.dll"))',
        "DWGSEATTEST", "_.QUIT", "_Yes", ""]).encode("ascii"))
    try:
        proc = run_console([args.acad_root.resolve() / "accoreconsole.exe", "/i", seed,
                            "/s", script, "/l", "en-US"], work / "host.log", 240)
    finally:
        require(digest(seed)==saved==digest(args.template), "Template or seed changed")
        if args.library:
            require(digest(work / "library.dwg")==args.sha==digest(args.library), "Library changed")
    events = work / "events.txt"
    if events.is_file():
        print(events.read_text(encoding="utf-8-sig"))
    failure = work / "failure.txt"
    if failure.is_file():
        raise RuntimeError(failure.read_text(encoding="utf-8-sig"))
    require(proc.returncode==0 and (work / "pass.txt").is_file(), "Core Console did not complete. See host.log")
    print("PASS", flush=True)

if __name__ == "__main__":
    main()
