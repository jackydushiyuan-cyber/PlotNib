"""Offline host adapter tests. Every external process launch is mocked."""
import hashlib
import json
from pathlib import Path
import runpy
import subprocess
import sys
import tempfile
import unittest
from unittest.mock import patch


here = Path(__file__).resolve().parent
target = here.parent / "tools" / "live" / "native_build.py"
module = runpy.run_path(str(target if target.is_file() else here / "native_build.py"))
build = module["build"]


def request():
    return {"mode": "strict", "spec": dict(
        walls=[dict(start=[0,0], end=[6000,0], thickness=250, height=3600)],
        openings=[dict(kind="window", wall=0, offset=1200, width=1500, height=2000, sill=900)])}


class Host(unittest.TestCase):
    def setUp(self):
        tmp = tempfile.TemporaryDirectory()
        self.addCleanup(tmp.cleanup)
        self.root = Path(tmp.name).resolve()
        self.exe, self.adapter = self.root/"python.exe", self.root/"t30.py"
        self.exe.touch()
        self.adapter.touch()
        self.host = dict(mode="architecture", visible=True, blocked="", linked=False,
                         hwnd=263, pid=567, active_hint="图一")
        self.identity = dict(mode="architecture", pid=567, hwnd=263, route="COM")
        self.change = lambda action, data: None
        self.calls = []
        self.preview = None
        self.w1 = patch.object(sys, "platform", "win32")
        self.w1.start()
        self.addCleanup(self.w1.stop)
        self.w2 = patch.object(subprocess, "run", side_effect=self.mock_adapter)
        self.w2.start()
        self.addCleanup(self.w2.stop)

    def run_build(self, data=None, **kw):
        return build(data if data is not None else request(), 567, python=self.exe, adapter=self.adapter, **kw)

    def fake_files(self, spec):
        folder = self.root / "天正建筑_20000101_000000_aabbccd"
        folder.mkdir()
        drawing = folder/"天正建筑平面_aabbccd.dwg"
        drawing.write_bytes(b"AC1032"+b"\0"*2000)
        self.expected = hashlib.sha256(drawing.read_bytes()).hexdigest()
        (folder/"输入.json").write_bytes(spec)
        path = folder/"核验.json"
        objects = [
            dict(type="TDbWall", handle="1A", index=0, source_index=0, start=[0,0], end=[6000,0],
                 thickness=250, height=3600, measured_area_m2=3.0, bbox=[[0,-125,0],[6000,125,3600]]),
            dict(type="TDbOpening", handle="2B", index=0, wall=0, source_wall=0,
                 point=[1200,0], width=1500, height=2000, kind="窗", sill=900, bbox=[[450,-125,0],[1950,125,0]])]
        output = dict(ok=True, **self.identity, file=str(drawing), reopened=str(drawing),
                      report=str(path), native=dict(TDbWall=1,TDbOpening=1), entities=2, cad_details=0, warnings=[])
        report = dict(output, objects=objects, details=[])
        self.change("saved", report)
        path.write_text(json.dumps(report), encoding="utf8")
        return output

    def mock_adapter(self, argv, **kwargs):
        self.assertEqual(argv[:6], [str(self.exe),"-I","-B","-X","utf8",str(self.adapter)])
        self.assertFalse(kwargs["shell"])
        self.assertEqual(kwargs["stdin"], subprocess.DEVNULL)
        action = argv[6]
        self.calls.append(action)
        if action == "instances":
            d = dict(ok=True, instances=[dict(self.host)])
        elif action == "status":
            self.assertEqual(argv[7:], ["--pid", "567"])
            d = dict(ok=True, **self.identity, missing=[], ready=True, sdi=0,
                     version="24.3", profile="TArch30V1", available_draw_tool="t30_draw_architecture")
        elif action == "preview":
            self.preview = Path(argv[7]).read_bytes()
            self.assertEqual(json.loads(self.preview)["mode"], "strict")
            d = dict(ok=True, units="mm", mode="architecture", mode_argument="strict",
                     requires_pid=True, tool="t30_draw_architecture", counts=dict(walls=1, openings=1))
        elif action == "draw":
            self.assertEqual(argv[8:], ["--pid", "567"])
            self.assertEqual(Path(argv[7]).read_bytes(), self.preview)
            d = self.fake_files(self.preview)
        else:
            self.fail(f"Unexpected {action}")
        self.change(action, d)
        return subprocess.CompletedProcess(argv, 0, json.dumps(d).encode(), b"")

    def test_verified_host_sequence(self):
        p = self.run_build()
        self.assertTrue(p["nativeVerified"])
        self.assertEqual(self.calls, ["instances", "status", "preview", "instances", "draw"])
        self.assertEqual(p["drawingSha256"], self.expected)

    def test_dry(self):
        self.assertFalse(self.run_build(preview_only=True)["nativeVerified"])
        self.assertEqual(self.calls, ["instances", "status", "preview"])

    def test_platform_and_missing_adapter(self):
        with patch.object(sys, "platform", "linux"), self.assertRaises(ValueError):
            self.run_build()
        with self.assertRaises(OSError):
            build(request(), 567, python=self.exe, adapter=self.root/"missing"/"t30.py")
        self.assertEqual(self.calls, [])

    def test_untrusted_options(self):
        for mod in ({"targets":{}},{"adapter":"x.py"},{"hosts":[]},{"mode":"compatible"},
                    {"pid":567},{"python":"x.exe"},{"commands":[]},{"output":"primary.dwg"}):
            with self.assertRaises(ValueError):
                self.run_build(dict(request(), **mod))
        for field, value in (("start", ["0\nerase",0]), ("thickness", True), ("script","abc"), ("height", float("nan"))):
            req = request()
            req["spec"]["walls"][0][field] = value
            with self.assertRaises(ValueError):
                self.run_build(req)
        with self.assertRaises(ValueError):
            build(request(), True, python=self.exe, adapter=self.adapter)
        self.assertEqual(self.calls, [])

    def test_no_guess(self):
        for action, mod in (("status",dict(hwnd=887)), ("status",dict(ready=False)),
                            ("status",dict(profile="other")), ("preview",dict(tool="t30_draw_compatible")),
                            ("preview",dict(mode_argument="detail")), ("preview",dict(ok=False))):
            self.change = lambda name, d: d.update(mod) if name == action else None
            with self.assertRaises(ValueError):
                self.run_build()
        self.assertNotIn("draw", self.calls)

    def test_multiple_and_blocked(self):
        self.change = lambda name,d: d["instances"].append(dict(self.host,pid=734)) if name == "instances" else None
        with self.assertRaises(ValueError):
            self.run_build()
        self.assertEqual(self.calls, ["instances"])
        self.host["blocked"] = "模态窗口"
        self.change = lambda name,d: None
        with self.assertRaises(ValueError):
            self.run_build()
        self.assertNotIn("status", self.calls)

    def test_document_switch(self):
        self.change = lambda name,d: self.host.update(active_hint="图二") if name == "preview" else None
        with self.assertRaises(ValueError):
            self.run_build()
        self.assertNotIn("draw", self.calls)

    def test_timeout_after_start_does_not_repeat(self):
        self.change = lambda name,d: d.update(ok=False, started=True, timeout=True) if name == "draw" else None
        with self.assertRaisesRegex(ValueError, "勿自动重试"):
            self.run_build()
        self.assertEqual(self.calls.count("draw"), 1)

    def test_no_compatibility_substitution(self):
        self.change = lambda name,d: d["objects"][1].update(type="AcDbBlockReference") if name == "saved" else None
        with self.assertRaisesRegex(ValueError, "原生类"):
            self.run_build()
        self.assertEqual(self.calls.count("draw"), 1)

    def test_bad_measured_area(self):
        self.change = lambda name,d: d["objects"][0].update(measured_area_m2=0) if name == "saved" else None
        with self.assertRaisesRegex(ValueError, "面积"):
            self.run_build()
        self.assertEqual(self.calls.count("draw"), 1)

    def test_window_box_change(self):
        self.change = lambda name,d: d["objects"][1]["bbox"][1].__setitem__(0,2100) if name == "saved" else None
        with self.assertRaisesRegex(ValueError, "实测位置"):
            self.run_build()
        self.assertEqual(self.calls.count("draw"), 1)

    def test_no_changed_output(self):
        self.change = lambda name,d: d.update(reopened="stale.dwg") if name == "draw" else None
        with self.assertRaisesRegex(ValueError, "身份"):
            self.run_build()
        self.assertEqual(self.calls.count("draw"), 1)


if __name__ == "__main__":
    unittest.main()
