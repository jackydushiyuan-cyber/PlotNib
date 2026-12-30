"""Pure Python protocol tests. No process, drawing or command invocation."""
from __future__ import annotations

import importlib.util
import json
import os
from pathlib import Path
import sys
import tempfile
import unittest

sys.dont_write_bytecode = True
ROOT = Path(__file__).resolve().parents[2]
SPEC = importlib.util.spec_from_file_location("local_trial_cli", ROOT / "tools/trial/trial.py")
cli = importlib.util.module_from_spec(SPEC)
SPEC.loader.exec_module(cli)
P, A, B = "d"*64, "a"*64, "b"*64
LINE = dict(op="line", layer="墙", a=[0, 0], b=[1800, 0])
BASE = dict(format="plotnib/trial-base/1", project=P, code="p0001", drawings=[
    dict(sheet="Plan.dwg", base=A), dict(sheet="立面.DWG", base=B), dict(sheet="unselected.dwg", base=A)])
OPS = [
    LINE,
    dict(op="circle", layer="轴号", center=[100, 300], radius=45),
    dict(op="arc", layer="门", center=[0, 0], radius=800, start=0, end=90),
    dict(op="polyline", layer="外墙", points=[[0, 0], [4000, 0], [4000, 3500]], closed=True),
    dict(op="text", layer="注释", at=[-1.25, 2], text="首层", height=350, rotation=-90),
    dict(op="insert", layer="表", at=[180, 0], block="窗表", rotation=90, scale=1),
    dict(op="copy", handle="ab", by=[900, 0]),
    dict(op="move", handle="AB", by=[300, 0]),
    dict(op="setText", handle="F2", text="房间"),
    dict(op="setLayer", handle="F3", layer="门窗"),
]


def plan(sha=A, operations=None):
    return dict(format="plotnib/1", base=sha, title="独立演示", operations=operations if operations is not None else [LINE])


def encoded(obj):
    return json.dumps(obj, ensure_ascii=False, separators=(",", ":")).encode("utf8")


class TrialCli(unittest.TestCase):
    def setUp(self):
        tmp = tempfile.TemporaryDirectory(prefix="trial-cli-")
        self.addCleanup(tmp.cleanup)
        self.tmp = Path(tmp.name)
        self.catalog = self.save("base.json", BASE)
        self.p1 = self.save("first-PRIVATE.json", plan(A, OPS))
        self.p2 = self.save("second-PRIVATE.json", plan(B))
        self.inspect = ["inspect", "--base", self.catalog]
        self.start = ["make", "--base", self.catalog, "--title", "门窗试改"]
        self.one = [*self.start, "--drawing", "plan.DWG", self.p1]
        self.two = [*self.one, "--drawing", "立面.dwg", self.p2]

    def save(self, name, value):
        path = self.tmp / name
        path.write_bytes(value if type(value) is bytes else encoded(value))
        return str(path)

    def invoke(self, argv, expected=0):
        status, data = cli.run(argv)
        self.assertEqual(status, expected, data[:300])
        self.assertTrue(data.isascii())
        self.assertLessEqual(len(data), cli.MAX_BYTES)
        self.assertNotIn(b"PRIVATE", data)
        self.assertNotIn(b"unselected.dwg", data)
        self.assertNotIn(str(self.tmp), data.decode("ascii"))
        out = json.loads(data)
        if expected:
            self.assertEqual(out["format"], "plotnib/trial-error/1")
            self.assertNotIn("drawings", out)
        return out

    def test_inspect_minimal(self):
        view = self.invoke(self.inspect)
        self.assertEqual(view["count"], 3)
        self.assertEqual(view["project"], P)
        self.assertEqual(view["code"], "p0001")
        self.assertTrue(view["readOnly"])
        self.assertFalse(view["mergeAuthorized"])
        self.assertNotIn("sheet", view)
        self.assertNotIn("base", view)
        self.assertNotIn("drawings", view)
        marked = self.invoke(self.inspect+["--sheet", "PLAN.DWG"])
        self.assertEqual((marked["sheet"], marked["base"]), ("Plan.dwg", A))
        self.assertNotIn(B, repr(marked))
        self.assertEqual(self.invoke(["--help"])["limits"]["operations"], 500)

    def test_exact_contract_and_no_writes(self):
        original = {p.name:p.read_bytes() for p in self.tmp.iterdir()}
        expected = dict(format="plotnib/trial/1", project=P, title="门窗试改", drawings=[
            dict(sheet="Plan.dwg", plan=plan(A, OPS)), dict(sheet="立面.DWG", plan=plan(B))])
        self.assertEqual(self.invoke(self.two), expected)
        self.assertEqual(cli.run(self.two)[1].decode("ascii").encode("cp936"), cli.run(self.two)[1])
        self.assertEqual(original, {p.name:p.read_bytes() for p in self.tmp.iterdir()})
        self.assertEqual(self.invoke([*self.one, "--drawing", "立面.DWG", self.p1], 2)["error"], "drawing_baseline_changed")

    def test_fail_without_leaking_paths(self):
        for bad in [[], ["--output", self.catalog], self.start, self.inspect+["--sheet", "missing-PRIVATE.dwg"],
                    self.one+["--drawing", "Plan.dwg", self.p1], self.one+["--base", self.catalog],
                    self.one+["--title", "extra"], self.inspect+["--sheet", "a.dwg", "--sheet", "b.dwg"],
                    [*self.start, "--drawing", "missing-PRIVATE.dwg", self.p1],
                    [*self.start, "--drawing", "Plan.dwg", str(self.tmp/"no-PRIVATE.json")],
                    self.two+["--merge"], self.one+["--output", "bad-PRIVATE.json"],
                    self.inspect+["--sheet", "<PRIVATE>"], ["inspect", "--bas", self.catalog]]:
            self.invoke(bad, 2)
        for bad in ["../input.json", "//network/PRIVATE.json", r"\\server\PRIVATE.json",
                    self.save("x.dwg", BASE), self.save("file.txt", BASE), self.save("empty.json", b"")]:
            self.invoke(["inspect", "--base", bad], 2)

    def test_strict_source(self):
        for code in ("P0001", "p0000", "p1", "p00001", "p123456789", "p0001\n", 1, None):
            with self.assertRaises(cli.Invalid):
                cli.baseline(dict(BASE, code=code))
        for obj in [dict(BASE, project=bad) for bad in ("NEW", "f"*63, "A"*64, "g"*64, 5, None)] + [
            dict(BASE, format="plotnib/1"), dict(BASE, options=[]), dict(BASE, drawings=[]),
            dict(BASE, drawings=[{}]), dict(BASE, drawings=[dict(sheet="Plan.dwg", base="NEW")]),
            dict(BASE, drawings=[dict(sheet="Plan.dwg", base=A, path="forbidden")]),
            dict(BASE, drawings=BASE["drawings"]+[dict(sheet="pLAN.dWG", base=B)]),
        ]:
            with self.assertRaises(cli.Invalid):
                cli.baseline(obj)
        many = [dict(sheet=f"p{i}.dwg", base=A) for i in range(501)]
        self.assertEqual(len(cli.baseline(dict(BASE, drawings=many[:500]))), 500)
        with self.assertRaises(cli.Invalid):
            cli.baseline(dict(BASE, drawings=many))

    def test_strict_json_and_limits(self):
        data = encoded(plan())
        for bad in [b"", b"[]", b"null", b"\xff", b"{}", data+b"{}", data[:-1]+b",}", data.decode().encode("utf16"),
                    data.replace(b'"base":', b'"\\u0062ase":null,"base":'),
                    data.replace(b'"op":', b'"op":"copy","op":'),
                    data.replace(b'"op":', b'"__type":"danger","op":'),
                    data.replace(b"1800", b"NaN"), data.replace(b"1800", b"1e999"),
                    data.replace(b"1800", b"1e-999"), data.replace(b"1800", b"01"),
                    b"["*6000+b"]"*6000, b"\xef\xbb\xbf"*2+data, b" "*(cli.MAX_BYTES-len(data)+1)+data]:
            self.invoke([*self.start, "--drawing", "plan.dwg", self.save("invalid.json", bad)], 2)
        for raw in [b"\xef\xbb\xbf"+data, data.replace(b'"base"', b'"b\\u0061se"'), b" "*(cli.MAX_BYTES-len(data))+data]:
            got = self.invoke([*self.start, "--drawing", "plan.dwg", self.save("valid.json", raw)])
            self.assertEqual(got["drawings"][0]["plan"], plan())

    def test_text_and_name_policy(self):
        for bad in ("", "a.dwg ", " X.dwg", r"temp\q.dwg", "a/q.dwg", "C:x.dwg", "a.dwg:extra",
                    "a.dwg\x00", ".dwg", "a.txt", "CON.dwg", "com1.more.dwg", "lpT¹ .DWG", "NUL.dwg",
                    "bad*.dwg", "bad?.dwg", "a|b.dwg", "z\u202ed.dwg", "a"*177+".dwg"):
            with self.assertRaises(cli.Invalid, msg=repr(bad)):
                cli.sheet_key(bad)
        self.assertEqual(cli.sheet_key("窗"*176+".dwg"), "窗"*176+".DWG")
        self.assertEqual(cli.sheet_key("Étude.dwg"), cli.sheet_key("ÉTUDE.DWG"))
        for a, b in (("ı", "I"), ("ſ", "S"), ("ß", "SS"), ("É", "é"), ("σ", "ς"), ("σ", "Σ"),
                     ("\u019b", "\ua7dc"), ("\u10d0", "\u1c90"), ("\u1f80", "\u1f88"),
                     ("\U00010428", "\U00010400")):
            self.assertNotEqual(cli.sheet_key(a+".dwg"), cli.sheet_key(b+".dwg"))
            source = self.save("case.json", dict(BASE, drawings=[dict(sheet=a+"Ab.dwg", base=A)]))
            select = ["inspect", "--base", source, "--sheet"]
            self.assertEqual(self.invoke([*select,a+"aB.DWG"])["sheet"], a+"Ab.dwg")
            self.assertIn("exact sheet name", self.invoke([*select,b+"Ab.dwg"], 2)["hint"])
        for bad in ["", "前后空格 ", "\x01", "X\u202aY", "X\u2067Y", "X\u2028Y", "A\x7f", "\ud800", "X"*141, "𠀀"*71]:
            self.invoke([*self.start[:-1], bad, *self.one[-3:]], 2)
        self.assertEqual(self.invoke([*self.start[:-1], "𠀀"*70, *self.one[-3:]])["title"], "𠀀"*70)
        self.assertEqual(cli.proposal(dict(plan(), title="A"*100), A), 1)
        with self.assertRaises(cli.Invalid):
            cli.proposal(dict(plan(), title="A"*101), A)


    def test_invalid_proposals(self):
        for bad in [dict(plan(), format="other"), dict(plan(), base="NEW"), dict(plan(), base=B),
                    dict(plan(), command="QSAVE"), dict(plan(), operations=[]), dict(plan(), operations=None),
                    dict(plan(), operations=[LINE]*501), dict(plan(), operations=[1])]:
            with self.assertRaises(cli.Invalid):
                cli.proposal(bad, A)
        for op in [dict(op="erase", handle="1"), dict(op="command", text="QSAVE"),
                   dict(LINE, layer="Defpoints"), dict(LINE, layer="x;z"), dict(LINE, b=[0, 0]),
                   dict(LINE, a=[True, 1]), dict(LINE, a=[0, 0, 0]), dict(LINE, a=[1e9+1, 0]),
                   dict(OPS[1], radius=0), dict(OPS[1], radius=1e8+1), dict(OPS[2], end=360),
                   dict(OPS[2], start=-1), dict(OPS[3], closed=0), dict(OPS[3], points=[[0,0],[1,0]]),
                   dict(OPS[3], points=[[0,0],[1,0],[0,0]]), dict(OPS[3], points=[[1,1],[1,1],[0,0]]),
                   dict(OPS[4], text="%<FIELD>%"), dict(OPS[4], height=0), dict(OPS[4], text="x"*241),
                   dict(OPS[5], block=r"file\path"), dict(OPS[5], scale=0), dict(OPS[5], rotation=361),
                   dict(OPS[6], by=[0, 0]), dict(OPS[7], handle="0ab"), dict(OPS[7], handle="a"*17),
                   dict(OPS[8], text="%%c"), dict(OPS[8], text="a\\b"), dict(OPS[9], path="bad"),
                   {"op": ["move"]}, {"op": "setText", "handle": "AB"}]:
            with self.assertRaises(cli.Invalid, msg=repr(op)[:96]):
                cli.proposal(plan(A, [op]), A)
        for op in OPS:
            for key in op:
                with self.assertRaises(cli.Invalid):
                    cli.proposal(plan(A, [{k:v for k,v in op.items() if k != key}]), A)

    def test_repeated_targets_and_operation_caps(self):
        copy_op, move_op = OPS[6:8]
        self.assertEqual(cli.proposal(plan(A, [copy_op, copy_op, move_op]), A), 3)
        for ops in [[move_op, copy_op], [move_op, dict(OPS[9], handle="ab")], [move_op, move_op]]:
            with self.assertRaises(cli.Invalid):
                cli.proposal(plan(A, ops), A)
        self.save("first-PRIVATE.json", plan(A, [LINE]*499))
        self.assertEqual(sum(len(d["plan"]["operations"]) for d in self.invoke(self.two)["drawings"]), 500)
        self.save("first-PRIVATE.json", plan(A, [LINE]*500))
        self.assertEqual(self.invoke(self.two, 2)["error"], "too_many_operations")
        self.invoke(self.one)
        points = [[i, 0] for i in range(2000)]
        poly = dict(OPS[3], points=points)
        self.assertEqual(cli.proposal(plan(A, [poly]*10), A), 10)
        for pts in [[poly]*11, [dict(poly, points=points+[[2000,0]])]]:
            with self.assertRaises(cli.Invalid):
                cli.proposal(plan(A, pts), A)

    def test_batch_caps_and_identical_sheets(self):
        rows = [dict(sheet=f"plan{i}.dwg", base=A) for i in range(33)]
        args = ["make", "--base", self.save("many.json", dict(BASE, drawings=rows)), "--title", "重复内容不同图名"]
        for i, row in enumerate(rows):
            args.extend(["--drawing", row["sheet"], self.p1])
            if i == 31:
                self.assertEqual(len(self.invoke(args)["drawings"]), 32)
        self.assertEqual(self.invoke(args, 2)["error"], "invalid_selection_count")
        # UTF-8 plans fit individually. The escaped ASCII wire form is larger than their input.
        long_text = dict(OPS[4], text="中"*240, layer="甲"*120)
        self.save("first-PRIVATE.json", plan(A, [long_text]*250))
        self.save("second-PRIVATE.json", plan(B, [long_text]*250))
        self.invoke(self.one)
        self.assertEqual(self.invoke(self.two, 2)["error"], "output_too_large")
        self.assertEqual(len(cli.wire("z"*(cli.MAX_BYTES-2))), cli.MAX_BYTES)
        with self.assertRaises(cli.Invalid):
            cli.wire("z"*(cli.MAX_BYTES-1))

    def test_invalid_reference_not_opened(self):
        # The selection is resolved fully before the first source proposal is read.
        from unittest.mock import patch
        with patch.object(cli, "read_json", side_effect=AssertionError("unselected proposal opened")):
            with self.assertRaises(cli.Invalid):
                cli.make(BASE, "预检", [("Plan.dwg", "never-read.json"), ("not-present.dwg", "other.json")])
        if os.name != "nt":
            alias = self.tmp / "alias.json"
            alias.symlink_to(self.catalog)
            self.invoke(["inspect", "--base", str(alias)], 2)


if __name__ == "__main__":
    unittest.main(verbosity=2)
