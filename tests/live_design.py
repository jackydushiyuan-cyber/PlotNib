"""Run with python -I -B -X utf8 tests/live_design.py. No CAD or network."""
from base64 import b64decode
from concurrent.futures import ThreadPoolExecutor
from pathlib import Path
import sys
from tempfile import TemporaryDirectory
import unittest

sys.path.insert(0, str(Path(__file__).resolve().parents[1]/"tools/live"))
import design


PNG = b64decode("iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAQAAAC1HAwCAAAAC0lEQVR42mNk+A8AAQUBAScY42YAAAAASUVORK5CYII=")
AUDIT = [{"group": g, "status": s, "title": "分项检查", "evidence": "演练"}
         for g, s in zip(("课设", "规范"), ("通过", "未通过"))]


class Lifecycle(unittest.TestCase):
    def setUp(self):
        self.temp = TemporaryDirectory()
        self.addCleanup(self.temp.cleanup)
        self.root = Path(self.temp.name)
        self.api = design.Design(self.root,example=True)
        self.dwg = self.root/"test.dwg"
        self.dwg.write_bytes(b"AC1027-test-header-only")

    def rev(self):
        return self.api.state(image=False)["revision"]

    def act(self, action="confirm", **kwargs):
        return self.api.submit(dict(revision=self.rev(), action=action, **kwargs))

    def register(self, kind, data):
        return self.api.provide(self.rev(), kind, data)

    def questions(self):
        return self.act(ratings=self.api.state()["ratings"])

    def parameters(self):
        self.questions()
        return self.act(answers={q["id"]: q["default"] for q in self.api.state()["schema"]["questions"]})


    def test_native_draft_requires_decision_and_separate_opt_in(self):
        import json
        from unittest.mock import patch
        spec = self.root / "draft.json"
        spec.write_text(json.dumps({"spec":{"walls":[]}}), encoding="utf-8")

        def call(*args):
            argv = ["design.py", "--root", str(self.root), "native", "--rev",
                    str(self.rev()), str(spec), "--pid", "123", *args]
            with patch.object(sys, "argv", argv):
                return design.main()

        with patch("runpy.run_path") as load:
            with self.assertRaises(ValueError):
                call("--draw-copy")
            load.assert_not_called()
            self.parameters()
            self.register("image", PNG)
            with self.assertRaises(ValueError):
                call()
            load.assert_not_called()
            self.act()
            rev = self.rev()
            from unittest.mock import Mock
            build = Mock(return_value={"ok": True})
            load.return_value = {"route":{"read_json":lambda path: json.loads(Path(path).read_bytes())},
                                 "build":build}
            self.assertFalse(call()["registered"])
            self.assertTrue(build.call_args.kwargs["preview_only"])
            self.assertFalse(call("--draw-copy")["registered"])
            self.assertFalse(build.call_args.kwargs["preview_only"])
            self.assertEqual(self.rev(), rev)

    def cad(self):
        self.parameters()
        self.register("image", PNG)
        self.act()
        self.register("cad", [self.dwg])
        return self.act()

    def test_basic(self):
        self.assertTrue(self.api.state()["demo"])
        self.assertIn("design-action", self.api.page())
        sample = design.sample()
        sample["questions"].append(dict(id="span", type="number", label="跨度",
                                        default=3600, min=2400, max=4200, step=300))
        self.assertFalse(self.register("schema", sample)["demo"])
        p = self.questions()
        self.assertEqual(p["suggested"], {})
        self.assertEqual(len(p["holds"]), 4)
        values = {q["id"]: q["default"] for q in sample["questions"]}
        with self.assertRaises(ValueError):
            self.act(answers=dict(values, span=3601))
        with self.assertRaises(ValueError):
            self.act(answers=dict(values, paired=0))
        self.assertEqual(self.act(answers=values)["stage"], 2)

    def test_priority_tie(self):
        ratings = self.api.state()["ratings"]
        for row in ratings.values():
            row["status"] = "verified"
        ratings["facade"]["priority"] = 70
        a = self.act(ratings=ratings)
        self.assertTrue(a["conflicts"][0]["tied"])
        self.assertNotIn("windowWidth", a["suggested"])
        self.act("back", target=0)
        ratings["facade"]["priority"] = 80
        b = self.act(ratings=ratings)
        self.assertEqual(b["suggested"]["windowWidth"], 2100)
        self.assertEqual(len(b["conflicts"][0]["votes"]), 2)
        self.act("back", target=0)
        ratings["facade"]["status"] = "excluded"
        c = self.act(ratings=ratings)
        self.assertEqual(c["suggested"]["windowWidth"], 1800)
        self.assertFalse(c["conflicts"])

    def test_search(self):
        raw = (Path(__file__).parent / "design/project.json").read_bytes()
        state = self.register("catalog", (raw, "窗宽"))
        self.assertEqual(len(state["catalog"]), 3)
        for key in state["catalog"]:
            self.assertEqual(state["ratings"][key]["status"], "pending")
        self.assertEqual(state["suggested"], {})
        with self.assertRaises(ValueError):
            self.register("catalog", (raw, "窗宽"))
        self.questions()
        with self.assertRaises(ValueError):
            self.register("catalog", (raw, "窗宽"))

    def test_generate(self):
        from unittest.mock import patch
        import assistants
        with patch.object(assistants, "profiles", return_value={"test": {"external": True}}), \
             patch.object(assistants, "invoke", return_value=design.sample()) as invoke:
            state = design.generate(self.api, 0, "匿名测试", "test")
            self.assertEqual(state["ratings"]["brief"]["status"], "pending")
            self.assertEqual(set(invoke.call_args.args[2]), {"brief", "instructions"})
            with self.assertRaises(ValueError):
                design.generate(self.api, 0, "过期重放", "test")
            self.assertEqual(invoke.call_count, 1)

    def test_concurrency(self):
        def save(_):
            try:
                design.Design(self.root).provide(0, "schema", design.sample())
                return "OK"
            except ValueError:
                return "stale"
        with ThreadPoolExecutor(max_workers=5) as pool:
            results = list(pool.map(save, range(5)))
        self.assertEqual(results.count("OK"), 1)
        self.assertEqual(self.rev(), 1)

    def test_gates_and_disallowed_input(self):
        for kind, data in [("image", PNG), ("cad", [self.dwg]), ("audit", AUDIT),
                           ("delivery", [self.dwg]), ("schema", dict(design.sample(), stage=4))]:
            with self.assertRaises(ValueError):
                self.register(kind, data)
        for data in [dict(action="confirm", revision=0, image="path"),
                     dict(action="back", revision=0, target=3),
                     dict(action="feedback", revision=0, note="重绘"),
                     dict(action="deliver", revision=0)]:
            with self.assertRaises(ValueError):
                self.api.submit(data)
        for key, value in (("id", "__proto__"), ("options", []), ("type", "html"),
                           ("default", 7), ("hint", "\x00"), ("onclick", "do something")):
            obj = design.sample()
            obj["questions"][0][key] = value
            with self.assertRaises(ValueError):
                self.register("schema", obj)
        self.assertEqual(self.rev(), 0)
        self.parameters()
        with self.assertRaises(ValueError):
            self.act()
        for data in (PNG[2:], PNG+b"extra", PNG[:-3], b"<svg>"):
            with self.assertRaises(ValueError):
                self.register("image", data)
        with self.assertRaises(ValueError):
            self.api.office(self.rev())

    def test_adjustment_and_resume(self):
        self.parameters()
        self.register("image", PNG)
        prev = self.rev()
        s = self.act("feedback", note="入口居中")
        self.assertNotIn("image", s)
        self.assertIn("png", self.api.state(prev))
        self.assertEqual(design.Design(self.root).state()["request"]["note"], "入口居中")
        self.register("image", PNG)
        self.act()
        self.assertEqual(self.api.office(self.rev())["format"], "plotnib/office-brief/2")
        with self.assertRaises(ValueError):
            self.act()
        self.register("cad", [self.dwg])
        self.act()
        self.register("audit", AUDIT)
        self.act()
        s = self.act("feedback", note="修改首层")
        self.assertEqual(s["stage"], 3)
        self.assertNotIn("auditBase", s)
        self.assertFalse(s["reports"])

    def test_delivery_checks_and_revision(self):
        self.cad()
        with self.assertRaises(ValueError):
            self.register("audit", [AUDIT[0]])
        self.register("audit", AUDIT)
        self.act()
        with self.assertRaises(ValueError):
            self.act(decision="open")
        self.act(decision="open", note="另核入口")
        other = self.root/"second.dwg"
        other.write_bytes(b"AC1027-test")
        with self.assertRaises(ValueError):
            self.register("delivery", [other])
        self.register("delivery", [self.dwg])
        with self.assertRaises(ValueError):
            self.act(acknowledge=False)
        snap = self.act(acknowledge=True)
        self.assertEqual(snap["stage"], 7)
        self.assertIn("会审意见未解决", snap["holds"])
        self.assertTrue(any("未通过" in row for row in snap["holds"]))
        current = self.act("back", target=1)
        self.assertFalse(current["reports"])
        self.assertNotIn("image", current)
        self.assertNotIn("answers", current)
        self.assertEqual(snap, self.api.state(snap["revision"]))


if __name__ == "__main__":
    unittest.main()
