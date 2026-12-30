"""No CAD, host process or GUI is involved in these tests."""
from pathlib import Path
import runpy
from types import SimpleNamespace
import unittest


here = Path(__file__).resolve().parent
file = here.parent / "tools/live/native_finish.py"
m = runpy.run_path(str(file if file.exists() else here / "native_finish.py"))


def dim(**fields):
    settings = dict(ObjectName="AcDbAlignedDimension", StyleName="mm", TextOverride="<>",
                    TextPrefix="", TextSuffix="", ToleranceDisplay=0, AltUnits=False,
                    LinearScaleFactor=1, ExtLine1Point=[0,0,0], ExtLine2Point=[3600,0,0],
                    TextPosition=[1800,200,0], Measurement=3600)
    return SimpleNamespace(**dict(settings, **fields))


class FinishTests(unittest.TestCase):
    def test_handles(self):
        self.assertEqual(m["handles"](["ad","1E"]), ["AD","1E"])
        for hs in [["1", "1"], ["A", "a"], ["0"], ["0x10"], ['1")exit'], ["1\n"], ["-2"]]:
            with self.assertRaises(ValueError):
                m["handles"](hs)

    def test_command(self):
        self.assertIn("TTextConv", m["command"]("TTextConv", ["a"]))
        with self.assertRaises(ValueError):
            m["command"]("OTHER", ["A"])
        with self.assertRaises(ValueError):
            m["command"]("TConvDim", ['1")exit'])
        with self.assertRaises(ValueError):
            m["inspect_command"]('1"')
        for code in [m["inspect_command"]("2ab"), m["command"]("TConvDim", ["A", "2B"])]:
            self.assertEqual(code.count("("), code.count(")"))
            self.assertEqual(code.count("\n"), 1)

    def test_explicit_approval(self):
        expression = m["inspect_command"]("5A")
        self.assertIn("0 1 32 33", expression)
        self.assertIn('not (assoc -3 (entget e (list "ACAD")))', expression)
        self.assertIn("assoc 13", expression)
        self.assertIn("assoc 14", expression)
        self.assertNotIn("setvar", expression)

    def test_rotated_uses_host_points(self):
        e = dim(ObjectName="AcDbRotatedDimension")
        del e.ExtLine1Point, e.ExtLine2Point
        self.assertIsNone(m["check_dim"](e, 50, "mm"))
        code = m["inspect_command"]("AB", capture=True)
        for text in ("assoc 11", "assoc 13", "assoc 14", "assoc 42", "assoc 50", "USERR5", "(distance a b)", "(car mid)", "(cadr mid)"):
            self.assertIn(text, code)
        self.assertEqual(code.count("("), code.count(")"))
        with self.assertRaises(ValueError):
            m["inspect_command"]("AB", float("nan"))

    def test_dim(self):
        self.assertEqual(m["check_dim"](dim(), 100, "mm"), 3600)
        self.assertEqual(m["check_dim"](dim(ExtLine2Point=[0,3600,0], TextPosition=[20,1800,0]), 50, "mm"), 3600)
        for change in [dict(ExtLine2Point=[-3600,0,0]),dict(TextOverride="9999"),
                       dict(TextOverride="%<Field>%"),dict(TextOverride="A<>"),dict(TextPrefix="~"),
                       dict(TextPosition=[1799,200,0]),dict(ExtLine2Point=[3600,30,0]),dict(Measurement=3599),
                       dict(LinearScaleFactor=2),dict(AltUnits=True),dict(ToleranceDisplay=2),dict(StyleName="w")]:
            with self.subTest(change=change), self.assertRaises(ValueError):
                m["check_dim"](dim(**change), 50, "mm")

    def test_before_after(self):
        before = dict(A="AcDbText", B="TDbWall", C="TDbText")
        after = dict(D="TDbText", B="TDbWall", C="TDbText")
        check = lambda d:m["audit_delta"](before, d, ["A"], {"TDbText"})
        self.assertEqual(check(after), ["D"])
        for changed in [dict(after, B="AcDbLine"),dict(after, E="TDbText"),before,dict(after,D="AcDbProxyEntity")]:
            with self.assertRaises(ValueError):
                check(changed)


if __name__ == "__main__":
    unittest.main()
