"""Optional Windows smoke test for an installed or locally compiled PlotNib.

Run with a trusted, empty metric acadiso.dwt. All drawings and logs are
generated inside a new temporary directory, never beside the template.
Only uses AutoCAD Core Console; desktop acceptance is described in README.
"""
import argparse
from hashlib import sha256
import json
import math
import os
from pathlib import Path
import re
import shutil
import sys
import tempfile
import xml.etree.ElementTree as ET

ROOT = Path(__file__).resolve().parents[1]
sys.path.insert(0, str(ROOT / "tools"))
from core_console import run_console
VERSION = ET.parse(ROOT/'PackageContents.xml').getroot().get('AppVersion')
MODULES = Path('Contents') / ('v'+VERSION)
DLL = MODULES/'PlotNib.dll'
LOAD = f'(command "_.NETLOAD" (strcat (getenv "APPDATA") "/Autodesk/ApplicationPlugins/PlotNib.bundle/{DLL.as_posix()}"))'


def check(ok, why):
    if not ok:
        raise RuntimeError(why)


def digest(path):
    return sha256(path.read_bytes()).hexdigest()


def check_bundle(local_copy=None):
    folder = (ROOT / "build/PlotNib.bundle" if local_copy is not None else
              Path(os.environ["APPDATA"]) / "Autodesk/ApplicationPlugins/PlotNib.bundle")
    manifest = (ROOT / "build/bundle.sha256").read_text(encoding="utf-8-sig").splitlines()
    check(len(manifest) == 3, "Expected one three-file bundle manifest. Run build.ps1 first.")
    pinned = {}
    for name in (Path("PackageContents.xml"), DLL, MODULES/'collaborate.html'):
        file = folder / name
        content = file.read_bytes()
        signature = sha256(content).hexdigest()
        check(signature.upper() + "  " + str(name) in manifest, "Bundle mismatch at " + str(name))
        if name == Path("PackageContents.xml"):
            check(content == (ROOT / name).read_bytes(), "Build this release before testing.")
        if local_copy is not None:
            # Capture exactly the bytes validated against the same manifest.
            # A parallel rebuild must never change the code used on reopen.
            file = local_copy / name.name
            with file.open("xb") as out:
                out.write(content)
        pinned[file] = signature
    return pinned


def check_console(text, report):
    # Core Console may return success after a failed AutoLISP expression.
    # Match interpreter and command-dispatch errors only, not PlotNib's
    # intentional refusal/cancel messages or the host's cleanup warning.
    failure = re.search(r"[;；]\s*(?:错误|error)\s*[:：]|"
                        r"(?:未知命令|无法识别的命令|unknown\s+command)(?=[\s:：'\"“]|$)", text, re.I)
    if failure:
        line = text.count("\n", 0, failure.start()) + 1
        raise RuntimeError(f"AutoLISP or unknown command failure in {report} at line {line}")


def verify_identity(text, expected):
    versions = re.findall(r"\bPN_BUILD ([0-9.]+) (core|desktop)\b", text)
    hashes = re.findall(r"\bPN_SHA256 ([a-f0-9]{64})\b", text)
    check(versions == [(VERSION + ".0", "core")] and hashes == [expected],
          "Loaded DLL differs from candidate or could not be identified")


def run(console, dwg, phase, commands, loader=None):
    # Static commands only. No changes to the installation or security preferences.
    script = dwg.parent / (phase + ".scr")
    report = script.with_suffix(".log")
    expected = os.getenv("PLOTNIB_TEST_DLL_SHA256")
    lines = [loader or LOAD, *(["PLOTNIBBUILD"] if expected else []), *commands, "_.QUIT", "_Yes", ""]
    with script.open("xb") as stream:
        stream.write("\r\n".join(lines).encode("mbcs", "strict"))
    result = run_console([console, "/i", dwg, "/s", script], report)
    check(result.returncode == 0, "Core Console failed. See " + str(report))
    check_console(result.text, report)
    if expected:
        verify_identity(result.text, expected)
        print("VERIFIED_HOST", result.pid, result.cleanup, flush=True)
    return result.text


def drawing_folder(dwg):
    return dwg.parent / ".plotnib" / sha256(dwg.name.upper().encode("utf8")).hexdigest()[:20]


def chain(dwg):
    root = dwg.parent / ".plotnib"
    entries = []
    parent = ""
    for n, p in enumerate(sorted(drawing_folder(dwg).glob("log/*.json")), 1):
        rec = json.loads(p.read_bytes())
        check(rec["Parent"] == parent and rec["Number"] == n and rec["File"] == dwg.name,
              "Broken revision chain")
        parent = digest(p)
        check(p.stem == f"{n:08}-{parent}", "Changed log")
        content = bytearray()
        for key in rec["Parts"]:
            check(len(key) == 64 and all(c in "0123456789abcdef" for c in key), "Bad object ID")
            b = (root / "objects" / key[:2] / (key[2:] + ".bin")).read_bytes()
            check(sha256(b).hexdigest() == key, "Changed chunk")
            content.extend(b)
        check(len(content) == rec["Bytes"] and sha256(content).hexdigest() == rec["Sha256"],
              "Bad historical DWG")
        entries.append(rec)
    check(entries and entries[-1]["Sha256"] == digest(dwg), "Live drawing mismatch")
    return entries


def check_task_page(page, snapshot, template):
    body = page.read_bytes()
    marker = b'<script type="application/json" id="dwg-session">'
    data, end, _ = body.partition(marker)[2].partition(b"</script>")
    check(body.count(marker) == 1 and end and json.loads(data) == json.loads(snapshot.read_bytes()),
          "Offline page does not represent the reopened drawing snapshot")
    witness = b'<meta name="dwg-report-sha256" content="'
    check(template.read_bytes().count(witness + b'">') == 1,
          "Rebuild the empty offline template with the report SHA-256 placeholder")
    check(body.count(witness) == 1 and witness + digest(snapshot).encode("ascii") + b'">' in body,
          "Offline page does not identify the exact exported snapshot")
    print("PASS: embedded snapshot and SHA-256 witness")


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--acad-root", type=Path, required=True)
    parser.add_argument("--template", type=Path, required=True)
    parser.add_argument("--local-build", action="store_true",
                        help="stage and verify the local build in the test folder without installing it")
    args = parser.parse_args()
    check(os.name == "nt", "This test requires Windows and AutoCAD 2024")
    console = (args.acad_root / "accoreconsole.exe").resolve(strict=True)
    template = args.template.resolve(strict=True)
    check(template.name.lower() == "acadiso.dwt", "Select the stock metric acadiso.dwt")
    td = Path(tempfile.mkdtemp(prefix="plotnib-test-")).resolve()
    print("Isolated test directory:", td, flush=True)
    dwg = td / "office.dwg"
    plan = td / "study.json"
    check(not str(td).startswith("\\\\") and not any(c in str(td) for c in "\r\n\""),
          "Use a local temporary directory")
    pinned = check_bundle(td if args.local_build else None)
    loader = '(command "_.NETLOAD" (strcat (getvar "DWGPREFIX") "PlotNib.dll"))' if args.local_build else LOAD
    print("Testing", "local build" if args.local_build else "installed build", VERSION,
          "DLL SHA-256", next(v for p, v in pinned.items() if p.name == DLL.name), flush=True)

    def smoke(phase, commands):
        def intact():
            check(all(digest(p) == v for p, v in pinned.items()), "Bundle changed during " + phase)
        intact()
        output = run(console, dwg, phase, commands, loader)
        intact()
        return output

    before = digest(template)
    shutil.copyfile(template, dwg)
    shutil.copyfile(ROOT / "examples/study.json", plan)
    first = smoke("create", ["DWGTRACK", "DWGAPPLY", str(plan), "APPLY", "DWGVERSIONS", "DWGCONTEXT"])
    check("PLOTNIB_APPLIED 4" in first, "Example was not saved. See create.log")
    revs = chain(dwg)
    check(len(revs) == 2 and revs[0]["Sha256"] == before and revs[1]["Action"] == "AI 协作"
          and revs[1]["Note"] == json.loads(plan.read_bytes())["title"], "Unexpected origin")
    snapshot = next(td.glob(".plotnib/*/tasks/*.json"))
    snap = json.loads(snapshot.read_bytes())
    check(snap["sha"] == digest(dwg) and not snap["incomplete"], "Snapshot mismatch")
    rows = snap["rows"]
    check([r["type"] for r in rows] == ["LWPOLYLINE", "LINE", "ARC", "TEXT"]
          and rows[0]["parts"][0] == [0, 300, 0, 0, 0, 0, 6600, 4200, 6600, 4200, 0, 1200, 0]
          and rows[1]["parts"][0] == [0, 300, 0, 300, 900]
          and math.isclose(rows[2]["parts"][0][-1], math.pi/2)
          and rows[3]["text"] == "办公室", "Unexpected drawing geometry")
    second = smoke("reopen", ["PLOTNIB", "DWGCONTEXT", "DWGTASK", "DWGDIFF", "DWGBACK", "DWGVERSIONS"])
    check(all(token in second for token in ("PLOTNIB_CONTEXT ", "PLOTNIB_PAGE ",
          "PLOTNIB_COMPARE ", "PLOTNIB_COPY ")), "Check reopen.log")
    check(chain(dwg) == revs and digest(template) == before, "Unexpected file change")
    check(len(list(td.glob(".plotnib/*/tasks/*.json"))) == 1, "Snapshot differs after reopen")
    check(len(list(td.glob(".plotnib/*/tasks/*.html"))) == 1, "Missing offline page")
    check_task_page(next(td.glob(".plotnib/*/tasks/*.html")), snapshot,
                    next(p for p in pinned if p.name == "collaborate.html"))
    check(digest(next(td.glob(".plotnib/compare/*.dwg"))) == before, "Bad comparison copy")
    print("PASS: example, origin, integrity, reopen, offline page and safe console fallback")


if __name__ == "__main__":
    main()
