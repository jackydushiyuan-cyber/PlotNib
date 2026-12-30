"""Unit tests and opt-in native tests for the isolated AutoCAD worker.

    python -I -B -X utf8 tests/live_cad.py
    python -I -B -X utf8 tests/live_cad.py --template path/to/acadiso.dwt

Only the second command starts AutoCAD Core Console. It makes a synthetic
drawing and library in a fresh scratch directory. No project is required.
"""
import argparse
from hashlib import sha256
import json
from pathlib import Path
import shutil
import sys
import tempfile
import unittest
from unittest.mock import patch

TOOLS = Path(__file__).resolve().parents[1] / "tools"
sys.path[:0] = [str(TOOLS / "live"), str(TOOLS)]
from core_console import run_console
import cad_edit as edit

MOVE = dict(op="move", handle="AB", by=[30, 40])
REPLACE = dict(op="replaceBlock", handle="12A", symbol="chair")


class TestInputs(unittest.TestCase):
    def test_positive(self):
        rows, paths = edit._prepare([MOVE, dict(op="setText", handle="2", text="配电间")], {})
        self.assertEqual(rows[0], MOVE)
        self.assertEqual(rows[1]["text"], "配电间")
        self.assertFalse(paths)

    def test_reject_invalid(self):
        for ops in ([], [MOVE, dict(MOVE, handle="ab")], [dict(MOVE, by=[0, 0])],
                    [dict(MOVE, by=[0, True])], [dict(MOVE, by=[1, 1000001])],
                    [dict(MOVE, handle="12+3")], [dict(MOVE, script="x")],
                    [dict(MOVE, op="command")], [REPLACE],
                    [dict(op="setText", handle="1", text="%<field>%")],
                    [dict(op="setText", handle="1", text="x\nline")]):
            with self.subTest(ops=ops), self.assertRaises(ValueError):
                edit._prepare(ops, {})

    def test_library_pin_and_output(self):
        with tempfile.TemporaryDirectory() as folder:
            root = Path(folder)
            source, library, out = root / "floor.dwg", root / "library.dwg", root / "result.dwg"
            source.write_bytes(b"AC1027-Fake")
            library.write_bytes(b"AC1032-Fake")
            conf = {"chair": dict(file=str(library), block="MyChair", label="椅子", sha256="0"*64)}
            with self.assertRaisesRegex(ValueError, "覆盖"):
                edit.apply(source, source, [REPLACE], conf)
            with patch.object(edit, "_host", return_value=root), patch.object(edit, "_compile") as c:
                with self.assertRaisesRegex(ValueError, "图库内容"):
                    edit.apply(source, out, [REPLACE], conf)
                c.assert_not_called()
            self.assertFalse(out.exists())
            self.assertEqual(source.read_bytes(), b"AC1027-Fake")

    def test_no_publish_after_failure(self):
        with tempfile.TemporaryDirectory() as folder:
            root = Path(folder)
            src, dst = root / "a.dwg", root / "b.dwg"
            src.write_bytes(b"AC1027-Fake")
            for payload, reopened in ((b"AC1032-New", True), (b"AC1027-New", False)):
                def fake(_, job):
                    (job / "output.dwg").write_bytes(payload)
                    return dict(ok=True, reopened=reopened, changes=[MOVE])
                with patch.object(edit, "_host", return_value=root), patch.object(edit, "_compile"), \
                     patch.object(edit, "_run", side_effect=fake), self.assertRaises(ValueError):
                    edit.apply(src, dst, [MOVE], {})
                self.assertFalse(dst.exists())


def check(value, text):
    if not value:
        raise RuntimeError(text)


def synthetic(root, template):
    """Generate two stock formats plus a separate marker library in a scratch directory."""
    seed = root / "seed.dwg"
    shutil.copyfile(template, seed)
    script = root / "fixture.scr"
    program = [
        '(setvar "FILEDIA" 0)', '(setvar "TILEMODE" 1)', '(setvar "INSUNITS" 4)',
        '(setq f (open (strcat (getvar "DWGPREFIX") "handles.txt") "w"))',
        '(defun mark () (write-line (cdr (assoc 5 (entget (entlast)))) f))',
        '(entmake \'((0 . "BLOCK")(2 . "Original")(70 . 0)(10 0.0 0.0 0.0)))',
        '(entmake \'((0 . "CIRCLE")(8 . "0")(10 0.0 0.0 0.0)(40 . 60.0)))',
        '(entmake \'((0 . "ENDBLK")))',
        '(entmake \'((0 . "INSERT")(2 . "Original")(10 500.0 500.0 0.0)(50 . 1.5707963267948966)))',
        '(mark)',
        '(entmake \'((0 . "INSERT")(2 . "Original")(10 1200.0 900.0 0.0)))',
        '(mark)',
        '(entmake \'((0 . "LINE")(10 0.0 0.0 0.0)(11 10.0 10.0 0.0)))',
        '(mark)',
        '(entmake \'((0 . "CIRCLE")(10 100.0 100.0 0.0)(40 . 20.0)))',
        '(mark)',
        '(entmake \'((0 . "TEXT")(10 50.0 50.0 0.0)(40 . 2.0)(1 . "old")))',
        '(mark)', '(close f)',
        '(command "_.SAVEAS" "2013" (strcat (getvar "DWGPREFIX") "AC1027.dwg"))',
        '(command "_.SAVEAS" "2018" (strcat (getvar "DWGPREFIX") "AC1032.dwg"))',
        '(entmake \'((0 . "BLOCK")(2 . "Alternate")(70 . 0)(10 25.0 15.0 0.0)))',
        '(entmake \'((0 . "LINE")(8 . "0")(10 0.0 0.0 0.0)(11 80.0 20.0 0.0)))',
        '(entmake \'((0 . "LINE")(8 . "0")(10 80.0 0.0 0.0)(11 0.0 20.0 0.0)))',
        '(entmake \'((0 . "ENDBLK")))',
        '(command "_.SAVEAS" "2013" (strcat (getvar "DWGPREFIX") "stock.dwg"))',
        '_.QUIT', '_Yes', ''
    ]
    script.write_bytes("\r\n".join(program).encode("ascii"))
    result = run_console([edit._host() / "accoreconsole.exe", "/i", seed, "/s", script], root / "fixture.log")
    check(result.returncode == 0 and (root / "stock.dwg").is_file(), "Synthetic fixture failed")
    return (root / "handles.txt").read_text("utf-8-sig").splitlines()


def native(template):
    check(template.name.lower() == "acadiso.dwt" and template.is_file(), "Use a stock metric acadiso.dwt.")
    contents = template.read_bytes()
    with tempfile.TemporaryDirectory(prefix="dwg-live-test-") as path:
        root = Path(path)
        first, untouched, line, circle, text = synthetic(root, template)
        stock = root / "stock.dwg"
        pin = sha256(stock.read_bytes()).hexdigest()
        lib = {"chair": dict(file=str(stock), block="Alternate", label="替代图例", sha256=pin)}
        ops = [dict(REPLACE, handle=first), dict(MOVE, handle=line),
               dict(op="copy", handle=circle, by=[-30, -40]), dict(op="setText", handle=text, text="办公室")]
        for version in ["AC1027", "AC1032"]:
            source, target = root / (version + ".dwg"), root / (version + "-done.dwg")
            raw = source.read_bytes()
            result = edit.apply(source, target, ops, lib)
            check(result["ok"] and result["reopened"] and result["format"] == version, "Failed native check")
            check(result["modelAfter"] == result["modelBefore"] + 1, "Copy count mismatch")
            item = result["changes"][0]
            check(item["block"] == "Alternate" and "500, 500" in item["after"] and
                  item["handle"] == item["target"] == first, "Unexpected replacement center or handle")
            check(len(item["geometry"]["before"]) > 10 and len(item["geometry"]["after"]) == 2,
                  "Expected original circle and replacement cross")
            check(result["changes"][-1]["after"] == "办公室", "Unicode text mismatch")
            check(source.read_bytes() == raw and sha256(stock.read_bytes()).hexdigest() == pin, "Input changed")
            check(result["sha256"] == sha256(target.read_bytes()).hexdigest(), "Output digest mismatch")
            print("PASS", version, "replaceBlock, move, copy, setText and reopen")
        more = edit.apply(target, root / "second.dwg", [dict(REPLACE, handle=untouched)], lib)
        check(more["changes"][0]["block"] == "Alternate", "Cannot reuse existing identical definition")
        bad = root / "bad.dwg"
        try:
            edit.apply(source, bad, [dict(MOVE, handle=line), dict(REPLACE, handle=circle)], lib)
        except RuntimeError as exc:
            check("静态块" in str(exc), "Unexpected rejection")
        else:
            raise RuntimeError("Incompatible selection was accepted")
        check(not bad.exists() and template.read_bytes() == contents, "Invalid partial result")
        print("PASS existing definition and all-or-nothing rejection")


if __name__ == "__main__":
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--template", type=Path)
    args = parser.parse_args()
    tests = unittest.main(argv=[sys.argv[0]], exit=False)
    if not tests.result.wasSuccessful():
        sys.exit(1)
    if args.template:
        native(args.template.resolve())
