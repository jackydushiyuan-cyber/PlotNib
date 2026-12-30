"""Create blank-window DWG pairs locally with AutoCAD 2024 Core Console.

Supply a trusted stock acadiso.dwt and your own AutoCAD directory. Only Python
standard-library modules are used. All drawings are fresh, disposable copies.
"""
from __future__ import annotations

import argparse
import hashlib
import json
import os
from pathlib import Path
import re
import shutil
import sys
import tempfile
import uuid

sys.path.insert(0, str(Path(__file__).resolve().parents[2] / "tools"))
from core_console import run_console


def check(condition, message):
    if not condition:
        raise RuntimeError(message)


def digest(path):
    return hashlib.sha256(path.read_bytes()).hexdigest()


def local(path):
    resolved = path.resolve(strict=True)
    check(not str(resolved).startswith("\\\\"), "Use a local path")
    return resolved


def profile(sheet):
    if sheet == "plan":
        return "C1", [(0, y, 1500, y) for y in (0, 80, 170, 250)] + [(750, 0, 750, 250)]
    return "C1_E", [(0, 0, 1500, 0), (0, 1800, 1500, 1800),
                    (0, 0, 0, 1800), (1500, 0, 1500, 1800), (750, 0, 750, 1800)]


def positions(sheet):
    return [(1500, 0), (4500, 0)] if sheet == "plan" else [(11500, 900), (14500, 900)]


def point(x, y):
    return f"{x}.0 {y}.0 0.0"


def verify_console(text, marker, code, log):
    # Core Console can print a Lisp error, accept the next command, print an
    # earlier truthy flag's marker and still exit 0. Check the full transcript.
    fatal = re.search(
        r"^\s*;\s*\S|(?:\berror|错误|錯誤)\s*[:：]|\blentityp\s+nil\b|"
        r"\b(?:fatal error|unhandled exception|unknown command|bad argument type|"
        r"invalid selection set|no function definition|malformed list|syntax error)\b|"
        r"未知命令|致命错误|未处理的异常|函数定义错误|命令已取消",
        text, re.IGNORECASE | re.MULTILINE)
    check(code == 0 and fatal is None and sum(s.strip() == marker for s in text.splitlines()) == 1,
          f"Core Console failed or issued an error. See {log}")


def run(console, drawing, commands, step, marker):
    # No user-supplied text, host configuration, or external plug-ins in the script.
    script = drawing.parent / (step + ".scr")
    log = drawing.parent / (step + ".log")
    lines = ['(setq winok (and (= (substr (getvar "ACADVER") 1 4) "24.3") '
             '(= (getvar "INSUNITS") 4) (= (getvar "TILEMODE") 1)))',
             *commands, f'(if winok (princ "\\n{marker}\\n"))', "_.QUIT", "_Yes", ""]
    with script.open("xb") as stream:
        stream.write("\r\n".join(lines).encode("ascii"))
    r = run_console([console, "/i", drawing, "/s", script, "/l", "en-US"], log)
    text = r.text
    verify_console(text, marker, r.returncode, log)
    return text


def make_entity(content):
    return f"(if winok (setq winok (entmake '({content}))))"


def insert(block, x, y):
    return make_entity(f'(0 . "INSERT")(8 . "0")(2 . "{block}")(10 {point(x,y)})'
                       '(41 . 1.0)(42 . 1.0)(43 . 1.0)(50 . 0.0)')


def creation(sheet):
    block, edges = profile(sheet)
    cmds = [f'(setq winok (and winok (not (tblsearch "BLOCK" "{block}")) '
            '(not (ssget "_X" \'((67 . 0))))))',
            make_entity(f'(0 . "BLOCK")(2 . "{block}")(70 . 0)(10 0.0 0.0 0.0)')]
    cmds += [make_entity(f'(0 . "LINE")(8 . "0")(10 {point(x,y)})(11 {point(u,v)})')
             for x, y, u, v in edges]
    cmds.append(make_entity('(0 . "ENDBLK")'))
    cmds += [insert(block, x, y) for x, y in positions(sheet)]
    return cmds


def select_at(block, x, y):
    return (f'(setq sel (ssget "_X" \'((0 . "INSERT")(2 . "{block}")'
            f'(10 {point(x,y)}))))')


def widen(sheet, width):
    block, _ = profile(sheet)
    return [select_at(block, *positions(sheet)[0]),
            '(setq winok (and winok sel (= (sslength sel) 1)))',
            '(if winok (setq rec (entget (ssname sel 0))))',
            f'(if winok (setq winok (entmod (subst (cons 41 (/ {width}.0 1500.0)) '
            '(assoc 41 rec) rec))))']


def verify(console, drawing, sheet, width, duplicate):
    block, edges = profile(sheet)
    n = 3 if duplicate else 2
    commands = [
        f'(setq cur (tblobjname "BLOCK" "{block}"))',
        f'(setq winok (and winok cur (setq sel (ssget "_X" \'((67 . 0)))) (= (sslength sel) {n})))',
    ]
    for x, y, u, v in edges:
        commands += ['(setq winok (and winok (setq cur (entnext cur)) (setq rec (entget cur))))',
                     '(setq winok (and winok (= (cdr (assoc 0 rec)) "LINE") '
                     f'(equal (cdr (assoc 10 rec)) \'({point(x,y)}) 0.00001) '
                     f'(equal (cdr (assoc 11 rec)) \'({point(u,v)}) 0.00001)))']
    # Count exactly five LINEs. A sixth visible member is invalid. On some
    # Core Console builds entnext returns nil instead of exposing ENDBLK.
    commands += ['(if winok (setq cur (entnext cur)))',
                 '(setq winok (and winok (or (null cur) (and (setq rec (entget cur)) '
                 '(= (cdr (assoc 0 rec)) "ENDBLK")))))']
    for index, (x, y) in enumerate(positions(sheet)):
        count = 2 if duplicate and not index else 1
        w = width if not index else 1500
        commands += [select_at(block, x, y), f'(setq winok (and winok sel (= (sslength sel) {count})))']
        for item in range(count):
            commands += [
                f'(if winok (setq rec (entget (ssname sel {item}))))',
                '(setq winok (and winok '
                f'(equal (* 1500.0 (cdr (assoc 41 rec))) {w}.0 0.00001) '
                '(equal (cdr (assoc 42 rec)) 1.0 0.00001) '
                '(equal (cdr (assoc 50 rec)) 0.0 0.00001)))',
                '(if winok (princ (strcat "\\nWINDOW_HANDLE " (cdr (assoc 5 rec)) "\\n")))',
            ]
    before = digest(drawing)
    log = run(console, drawing, commands, "reopen", "WINDOW_SHAPE_OK")
    handles = re.findall(r"^WINDOW_HANDLE ([0-9A-Fa-f]+)\r?$", log, re.M)
    check(len(set(handles)) == len(handles) == n, "Missing or repeated handles")
    check(before == digest(drawing), "Read-only verification changed the sample")
    return handles


def generate(console, template, root):
    original = digest(template)
    manifest = {"units": "mm", "axes": {"plan": [0, 0, 0], "front": [10000, 900, 0]},
                "template_sha256": original, "samples": {}}
    for mode in ("base", "duplicate", "conflict"):
        (root / mode).mkdir()
        for sheet in ("plan", "front"):
            stage = root / "scratch" / mode / sheet
            stage.mkdir(parents=True)
            dwg = stage / "sample.dwg"
            output = root / mode / (sheet + ".dwg")
            duplicate = mode == "duplicate" and sheet == "plan"
            width = (1800 if sheet == "plan" else 1700) if mode == "conflict" else 1500
            base = root / "base" / (sheet + ".dwg")
            shutil.copyfile(template if mode == "base" else base, dwg)
            commands = []
            if mode == "base":
                commands = creation(sheet)
            elif duplicate:
                commands = [insert("C1", 1500, 0)]
            elif mode == "conflict":
                commands = widen(sheet, width)
            if commands:
                commands += ['(if winok (command "_.ZOOM" "_Extents"))',
                             '(if winok (command "_.QSAVE"))']
                run(console, dwg, commands, "draw", "WINDOW_SCRIPT_OK")
            handles = verify(console, dwg, sheet, width, duplicate)
            if mode != "base":
                previous = manifest["samples"]["base/" + sheet]["handles"]
                check(set(previous) <= set(handles), "Existing handles changed")
            shutil.copyfile(dwg, output)
            check(digest(output) == digest(dwg), "Output differs from verified drawing")
            # Handle discovery is positional, not tied to a specific template or build.
            # The duplicate case intentionally has no unique first handle.
            manifest["samples"][mode + "/" + sheet] = dict(
                handles=handles, firstHandle=None if duplicate else handles[0],
                firstCandidates=handles[:-1], secondHandle=handles[-1],
                firstWidth=width, duplicate=duplicate, sha256=digest(output))
            print(mode, sheet, width, handles, flush=True)
    check(digest(template) == original, "Template changed")
    # Only a completed run publishes a manifest. Consumers need not guess the
    # newest directory when two generators use the same --out-parent.
    pending = root / "fixtures.pending"
    pending.write_text(json.dumps(manifest, indent=2), encoding="utf-8")
    pending.rename(root / "fixtures.json")


def main():
    p = argparse.ArgumentParser(description=__doc__)
    p.add_argument("--acad-root", type=Path, required=True)
    p.add_argument("--template", type=Path, required=True)
    p.add_argument("--out-parent", type=Path, default=Path(tempfile.gettempdir()))
    args = p.parse_args()
    check(os.name == "nt", "Windows and AutoCAD 2024 required")
    console = local(args.acad_root / "accoreconsole.exe")
    template = local(args.template)
    check(template.is_file() and template.name.lower() == "acadiso.dwt", "Use a stock acadiso.dwt")
    parent = local(args.out_parent)
    root = parent / ("dtwin-" + uuid.uuid4().hex[:10])
    root.mkdir()
    print("Isolated directory", root, flush=True)
    generate(console, template, root)
    print("PASS six verified window fixtures", root, flush=True)


if __name__ == "__main__":
    main()
