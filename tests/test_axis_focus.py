"""Portable read-only smoke and adversarial tests for axis_focus.py."""
import hashlib
import importlib.util
import json
from pathlib import Path
import subprocess
import sys
import tempfile
import unittest


HERE = Path(__file__).resolve().parent
CLI = HERE.parent / "tools/set-comments/axis_focus.py"
spec = importlib.util.spec_from_file_location("_test_axis_focus", CLI)
axis = importlib.util.module_from_spec(spec)
spec.loader.exec_module(axis)


def row(h, kind, layer, *parts, **extra):
    return dict(h=h, type=kind, layer=layer, parts=list(parts), **extra)


def drawing(x=100, name="floor.dwg"):
    rows = [
        row("10", "INSERT", "label", [1,x,0,10], [4,x,0,12,0,"5",1,2,1],
            block="轴号-5-100", placement=[x,0,1,0]),
        row("11", "LINE", "轴线", [0,x,10,x,500]),
        row("12", "LINE", "walls", [0,-1e4,0,1e4,0]),
        row("13", "INSERT", "chairs", [1,x+40,10,35], block="chair"),
        row("14", "ARC", "walls", [2,x-100,0,90,0,1]),
        row("15", "DIMENSION", "label", [0,x,0,x,200], measure=200),
        row("16", "TEXT", "label", [4,x,0,20,0,"secret",0,0,1], text="secret"),
        row("17", "INSERT", "chairs", [1,x+30,10,5], block="far"),
    ]
    layers = [dict(name=k) for k in ("轴线","label","walls","chairs","A-GRID")]
    return dict(format="dwg-context/1", name=name, sha="1"*64, unit="Millimeters",
                layers=layers, rows=rows, incomplete=0)


def snapshot(*drawings):
    return json.dumps(dict(format="plotnib/set-view/1", code="p0001", project="a"*64,
                           drawings=[dict(version=n+1, drawing=d) for n,d in enumerate(drawings)])).encode()


class AxisFocus(unittest.TestCase):
    def test_multiple_drawings_and_envelopes(self):
        result = axis.focus(snapshot(drawing(), drawing(350, "other.dwg")), axis="5", band=10)
        self.assertTrue(result["readOnly"])
        self.assertEqual([s["at"] for s in result["sheets"]], [100,350])
        self.assertEqual(result["total"], 14)
        self.assertEqual(result["sheets"][0]["counts"]["crossesBand"], 1)
        by = {r["h"]:r for r in result["items"] if r["sheet"] == "S1"}
        self.assertEqual(by["12"]["relation"], "crossesBand")
        self.assertTrue(by["13"]["verifyBasePoint"])
        self.assertTrue(by["15"]["verifyExtensionPoints"])
        self.assertNotIn("17", by)
        self.assertNotIn("secret", json.dumps(result))
        self.assertNotIn("floor.dwg", json.dumps(result))

    def test_native_circle_text_y_and_layers(self):
        d = drawing()
        d["rows"] = [row("1", "CIRCLE", "A-GRID", [1,20,35,10]),
                     row("2", "TEXT", "label", [4,20,35,10,0,"A",1,2,1], text="A"),
                     row("3", "LINE", "A-GRID", [0,30,35,300,35])]
        got = axis.focus(snapshot(d), axis="a", direction="Y", layers=["label"], labels=True, names=True)
        self.assertEqual(got["total"], 1)
        self.assertEqual(got["sheets"][0]["at"], 35)
        self.assertEqual(got["sheets"][0]["name"], "floor.dwg")
        self.assertEqual(got["items"][0]["text"], "A")
        self.assertEqual(axis.focus(snapshot(d), axis="A")["sheets"][0]["status"], "noLine")
        d["rows"][1]["parts"][0][5] = "AA"
        self.assertEqual(axis.focus(snapshot(d), axis="A", direction="Y")["total"], 0)

    def test_scope_and_ambiguity(self):
        d = drawing()
        for h, r in enumerate(drawing(990)["rows"][:2], 20):
            d["rows"].append(dict(r, h=str(h)))
        raw = snapshot(d, drawing(500,"elevation.dwg"))
        got = axis.focus(raw, axis="5")
        self.assertEqual(got["sheets"][0]["status"], "ambiguous")
        self.assertEqual(got["sheets"][0]["positions"], [100,990])
        self.assertTrue(all(r["sheet"] == "S2" for r in got["items"]))
        selected = axis.focus(raw, at=990, sheets=["S1"], band=0, layers=["轴线"])
        self.assertEqual([r["h"] for r in selected["items"]], ["21"])
        d["rows"][1]["layer"] = "walls"
        got = axis.focus(snapshot(d), axis="5", grid=["WALLS"])
        self.assertEqual(got["sheets"][0]["at"],100)

    def test_clipping_and_protection(self):
        d = drawing()
        d["rows"].append(row("AB", "LWPOLYLINE", "walls", [0]+[0,2]*20+[200,15]))
        d["rows"].append(row("FE", "TCH_WALL", "walls", partial=True, locked=True, guard="native:TCH_WALL"))
        d["rows"][3].update(partial=True, locked=True, guard="proxy:CHAIR")
        d["rows"][6]["text"] = "https://example.org"
        got = axis.focus(snapshot(d), axis="5", band=10, labels=True)
        self.assertEqual(got["sheets"][0]["counts"]["unlocated"], 1)
        by = {r["h"]:r for r in got["items"]}
        self.assertTrue(by["AB"]["truncated"])
        self.assertEqual(by["AB"]["span"], [0,200])
        self.assertTrue(by["13"]["locked"] and by["13"]["partial"])
        self.assertNotIn("example.org",json.dumps(got))
        d["unit"]="Inches"
        self.assertEqual(axis.focus(snapshot(d), at=10)["sheets"][0]["status"], "checkUnits")

    def test_pages_require_same_source_and_filters(self):
        raw = snapshot(drawing())
        first = axis.focus(raw, axis="5", limit=2)
        self.assertEqual(first["nextOffset"], 2)
        self.assertEqual(first["snapshot"],hashlib.sha256(raw).hexdigest())
        args = dict(axis="5", offset=2, expect=first["query"])
        second = axis.focus(raw, **args)
        self.assertIsNone(second["nextOffset"])
        self.assertEqual(second["returned"]+2, first["total"])
        self.assertRaises(axis.core.Invalid, axis.focus, raw+b" ", **args)
        self.assertRaises(axis.core.Invalid, axis.focus, raw, **args, labels=True)
        self.assertRaises(axis.core.Invalid, axis.focus, raw, **args, layers=["walls"])
        self.assertRaises(axis.core.Invalid, axis.focus, raw, offset=1, at=10)
        self.assertEqual(axis.focus(raw, axis="5",summary=True)["items"], [])

    def test_bad_sources_and_limits(self):
        d = drawing()
        raw = snapshot(d)
        for bad in [raw.replace(b'"code":',b'"code":"p0001","code":'), snapshot(d,d),
                    snapshot(dict(d, rows=d["rows"]*2)), b"{}"]:
            self.assertRaises(axis.core.Invalid, axis.focus, bad, axis="5")
        for opts in ({}, {"axis":"5","at":35}, {"axis":"*"}, {"at":float("nan")},
                     {"at":5,"band":-1},{"at":5,"sheets":["S2"]},{"at":5,"limit":513}):
            self.assertRaises(axis.core.Invalid,axis.focus,raw,**opts)

    def test_read_only_cli(self):
        with tempfile.TemporaryDirectory() as root:
            f = Path(root) / "view.json"
            src = snapshot(drawing())
            f.write_bytes(src)
            args = [sys.executable,"-I","-B","-X","utf8",str(CLI),"--snapshot",str(f),"--axis","5"]
            ok = subprocess.run(args, capture_output=True, cwd=root, check=True)
            self.assertEqual(json.loads(ok.stdout)["format"], axis.FORMAT)
            fail = subprocess.run(args+["--axis","6"], capture_output=True, cwd=root)
            self.assertEqual(fail.returncode,2)
            self.assertIn("error",json.loads(fail.stderr))
            self.assertEqual(list(Path(root).iterdir()), [f])
            self.assertEqual(f.read_bytes(), src)


if __name__ == "__main__":
    unittest.main()
