"""Offline tests with fictitious rules. No live CAD, network, or real code decisions."""
import copy
import hashlib
import importlib.util
from itertools import product
import json
from pathlib import Path
import socket
import subprocess
import sys
import tempfile
import unittest
from unittest.mock import patch

HERE = Path(__file__).resolve().parent
PROJECT, REPORT, SCOPE = HERE / "project.json", HERE.parent / "bridge" / "demo.json", HERE / "scope.json"
SCRIPT = HERE.parents[1] / "tools" / "design-review" / "review.py"
spec = importlib.util.spec_from_file_location("review", SCRIPT)
review = importlib.util.module_from_spec(spec)
spec.loader.exec_module(review)
bridge = review.bridge


def load(path):
    return json.loads(path.read_bytes())


def assessment(project=PROJECT, report=REPORT):
    return review.Assessment(str(project), str(report))


def select(audit, confirmed=True):
    """Test-only simulation of someone choosing all terms for the first eight rows."""
    view = audit.inspect()
    scope = view["Template"]
    for row in scope["Windows"]:
        row["Confirmed"] = confirmed
        row["Rules"] = [dict(Source=t["Source"], Entry=t["Entry"]) for t in view["Rules"]]
    return scope


def verify(audit, scope):
    digest = hashlib.sha256(bridge.compact(scope).encode()).hexdigest()
    return audit.check(scope, digest)


def process(*args):
    return subprocess.run([sys.executable, "-I", "-B", "-X", "utf8", str(SCRIPT),
                           "--project", str(PROJECT), "--report", str(REPORT), *args],
                          capture_output=True, timeout=15)


class Design(unittest.TestCase):
    def setUp(self):
        self.audit = assessment()
        self.scope = select(self.audit)
        self.project = load(PROJECT)
        self.report = load(REPORT)

    def reload(self):
        with tempfile.TemporaryDirectory() as folder:
            project = Path(folder) / "project.json"
            report = Path(folder) / "report.json"
            project.write_bytes(PROJECT.read_bytes() if self.project == load(PROJECT) else json.dumps(self.project).encode())
            report.write_bytes(REPORT.read_bytes() if self.report == load(REPORT) else json.dumps(self.report).encode())
            return assessment(project, report)

    def run_selected(self, chosen=None):
        audit = self.reload()
        scope = select(audit)
        scope["Windows"] = scope["Windows"][2:]
        if chosen:
            row = scope["Windows"][0]
            row["Rules"] = [r for r in row["Rules"] if r["Source"] in chosen]
        return verify(audit, scope)

    def test_real_workbench_format_and_example(self):
        self.assertEqual(self.scope, load(SCOPE), "If checkout changed line endings, recheck the sample hashes.")
        result = self.audit.check(*bridge.read_once(str(SCOPE)))
        self.assertEqual(result["State"], "fail")
        self.assertEqual(result["Code"]["Counts"], {"pending": 5, "fail": 1})
        self.assertEqual(result["Course"]["Counts"], {"pending": 2, "pass": 1})
        self.assertEqual(result["Design"][2]["Widths"], {"Plan": 1500, "Front": 1500})
        self.assertNotIn("888", str(result["Design"][2]["Widths"]))
        self.assertTrue(result["ReadOnly"])
        self.assertEqual(result["Design"][0]["Widths"], {"Plan": 1800, "Front": 1700})

    def test_priority_does_not_override_assessment(self):
        first = self.run_selected()
        draft = first["Design"][0]["Draft"]
        self.assertEqual(draft["Min"], 1500)
        self.assertEqual(draft["Accepted"], ["test_course"])
        self.assertEqual(draft["Pending"], ["test_candidate"])
        self.assertEqual(draft["Conflicts"], [{"Higher":"test_course", "Lower":"test_engineering"}])
        self.assertTrue(first["Code"]["Rows"][1]["Mandatory"])
        self.assertEqual(first["Code"]["Rows"][1]["Reasons"], ["outside_required_range"])
        del self.project["sources"][0]["entries"][0]["level"]
        second = self.run_selected()
        draft = second["Design"][0]["Draft"]
        self.assertEqual(draft["Accepted"], ["test_engineering"])
        self.assertEqual((draft["Min"], draft["Max"]), (1600, None))
        for result in (first, second):
            self.assertEqual((result["Course"]["Status"], result["Code"]["Status"]), ("pass", "fail"))

    def test_tie_and_intersection(self):
        src = self.project["sources"]
        src[1]["level"] = 5
        result = self.run_selected()
        draft = result["Design"][0]["Draft"]
        self.assertEqual((draft["Status"], draft["Min"], draft["Max"]), ("tie", None, None))
        self.assertCountEqual(draft["Conflicts"][0]["Tie"], ["test_course", "test_engineering"])
        src[1]["entries"][0]["rule"]["value"] = 1450
        result = self.run_selected({"course", "engineering"})
        draft = result["Design"][0]["Draft"]
        self.assertEqual((draft["Min"], draft["Max"]), (1500, 1500))
        self.assertEqual(result["State"], "evaluated")
        self.assertEqual(result["Code"]["Status"], "pass")
        self.assertEqual(result["Selected"], 1)
        self.assertEqual(result["PendingWindows"], 2)

    def test_all_priority_combinations_for_exclusive_fixture(self):
        # Each pair in this fixture is incompatible. A sole verified highest
        # priority must win, or the tied highest terms must remain undecided.
        for ranks in product(range(1,6), repeat=3):
            for active in (True, False):
                for src, rank in zip(self.project["sources"], ranks):
                    src["entries"][0]["level"] = rank
                candidate = self.project["sources"][2]
                candidate["status"] = "verified" if active else "pending"
                candidate["entries"][0]["verified"] = active
                _, rules = review.project(self.project, "d"*64)
                all_rules = list(rules.values())
                result = review.suggest(all_rules, True)
                eligible = all_rules if active else all_rules[:2]
                highest = max(t["Priority"] for t in eligible)
                winners = [t["Entry"] for t in eligible if t["Priority"] == highest]
                if len(winners) > 1:
                    self.assertEqual(result["Status"], "tie")
                    self.assertEqual((result["Min"], result["Max"]), (None, None))
                    self.assertEqual(len(result["Conflicts"]), len(winners) * (len(winners)-1) // 2)
                else:
                    self.assertEqual(result["Accepted"], winners)
                    self.assertEqual(len(result["Conflicts"]), len(eligible)-1)
                self.assertEqual(result["Pending"], [] if active else ["test_candidate"])

    def test_user_must_confirm(self):
        result = verify(self.audit, select(self.audit, False))
        self.assertEqual(result["State"], "pending")
        self.assertTrue(all(x["Draft"]["Status"] == "pending" for x in result["Design"]))
        for track in ("Course", "Code"):
            self.assertTrue(all(r["Status"] == "pending" and "scope_unconfirmed" in r["Reasons"]
                                for r in result[track]["Rows"]))

    def test_source_and_entry_verified_separately(self):
        src = self.project["sources"][2]
        for source_ok, entry_ok, enabled in [(False, True, True), (True, False, True), (True, True, False)]:
            src["enabled"] = enabled
            src["status"] = "verified" if source_ok else "pending"
            src["entries"][0]["verified"] = entry_ok
            result = self.run_selected({"candidate"})
            self.assertEqual(result["Code"]["Status"], "pending")
            self.assertEqual(result["Course"]["Status"], "not_assessed")
            self.assertEqual(result["Design"][0]["Draft"]["Accepted"], [])
        src["enabled"] = True
        self.assertEqual(self.run_selected({"candidate"})["Code"]["Status"], "fail")
        src["kind"] = "其他"
        self.assertEqual(self.run_selected({"candidate"})["Code"]["Status"], "pending")

    def test_unknown_divisions_and_stale(self):
        result = verify(self.audit, self.scope)
        self.assertIn("identity_stale", result["Course"]["Rows"][0]["Reasons"])
        self.assertIn("divisions_unknown", result["Course"]["Rows"][1]["Reasons"])
        self.assertTrue(all(row["Status"] == "pending" for row in result["Course"]["Rows"][:2]))
        self.assertEqual(result["Design"][1]["SourceHeadId"], "d"*64)
        for row in result["Code"]["Rows"]:
            if row["Row"] < 3:
                self.assertEqual(row["Status"], "pending")

    def test_no_geometry_or_warning_bypasses(self):
        self.report["Warnings"] = ["internal"]
        self.assertEqual(self.run_selected({"course"})["Course"]["Status"], "pending")
        self.report["Warnings"] = []
        row = self.report["Rows"][2]
        row.update(Status="missing", Front=None)
        result = self.run_selected({"course"})
        self.assertEqual(result["State"], "pending")
        self.assertIn("missing_front", result["Course"]["Rows"][0]["Reasons"])

    def test_equal_values_in_preview_never_pass(self):
        row = self.report["Rows"][2]
        row.update(Link=None, Status="exact", OldPlan=None, OldFront=None)
        self.report.update(Mode="suggestions", LinkHead="", Rows=[row])
        audit = self.reload()
        result = verify(audit, select(audit))
        self.assertEqual(result["State"], "pending")
        self.assertIn("window_exact", result["Course"]["Rows"][0]["Reasons"])

    def test_precision_and_both_views(self):
        r = self.report["Rows"][2]
        for key in ("Front", "OldFront"):
            r[key]["Right"] += .005
        result = self.run_selected({"course"})
        self.assertEqual(result["Course"]["Status"], "fail")
        self.project["sources"][0]["entries"][0]["rule"].update(op="max", value=1500.005)
        self.assertEqual(self.run_selected({"course"})["Course"]["Status"], "pass")

    def test_pinned_projects_sheets_and_scope(self):
        for key in ("Cad", "Spec"):
            for prop in self.scope[key]:
                scope = copy.deepcopy(self.scope)
                scope[key][prop] = "different"
                result = verify(self.audit, scope)
                self.assertEqual(result["State"], "stale")
                self.assertFalse(result["Design"] or result["Course"]["Rows"] or result["Code"]["Rows"])
        self.project["values"]["window_width_mm"] = 1000
        self.assertEqual(verify(self.reload(), self.scope)["Issues"], ["spec_changed"])
        self.report["Rows"][0]["PlanLabel"] = "different"
        self.assertEqual(verify(self.reload(), self.scope)["Issues"], ["spec_changed", "cad_changed"])

    def test_preview_cannot_change_pins_or_rules(self):
        view = self.audit.inspect()
        changed = view["Template"]
        changed["Cad"]["Sheets"]["S1"] = "f"*64
        changed["Spec"]["Revision"] = "other"
        view["Rules"][0]["Reasons"].clear()
        self.assertEqual(verify(self.audit, changed)["Issues"], ["spec_changed", "cad_changed"])
        self.assertEqual(verify(self.audit, self.scope)["Design"][2]["Draft"]["Pending"], ["test_candidate"])

    def test_preview_bounds_and_caps(self):
        src = self.project["sources"][0]
        for i in range(70):
            e = copy.deepcopy(src["entries"][0])
            e["id"] = f"rule{i}"
            src["entries"].append(e)
        audit = self.reload()
        view = audit.inspect()
        self.assertEqual((view["RuleCount"],len(view["Rules"]),view["OmittedRules"]), (73,64,9))
        self.assertEqual(audit.inspect(3)["Template"]["Windows"], [])
        with self.assertRaises(bridge.Invalid):
            verify(audit, select(audit))
        scope = select(self.audit)
        scope["Windows"] = scope["Windows"] * 168
        with self.assertRaises(bridge.Invalid):
            verify(self.audit, scope)

    def test_wrong_identity_and_input_rejected(self):
        for key, value in (("Row", True), ("Row", 4), ("Confirmed", 1), ("Plan", {"Handle":"A1"}),
                           ("Link", "9"*64), ("SourceHeadId", "b"*64), ("Path", "unknown"), ("Rules", []),
                           ("Rules", [{"Source":"bad", "Entry":"test_course"}]),
                           ("Rules", self.scope["Windows"][0]["Rules"]*2)):
            scope = copy.deepcopy(self.scope)
            scope["Windows"][0][key] = value
            with self.assertRaises(bridge.Invalid):
                verify(self.audit, scope)
        self.scope["Windows"].append(self.scope["Windows"][0])
        with self.assertRaises(bridge.Invalid):
            verify(self.audit, self.scope)
        self.scope["Windows"] = []
        result = verify(self.audit, self.scope)
        self.assertEqual(result["State"], "pending")
        self.assertEqual(result["Course"]["Status"], "not_assessed")

    def test_invalid_workbench_rule_rejected(self):
        for area, key, value in [(0, "status", True), (0, "enabled", 1), (0, "level", "5"),
                                 (0, "id", "constructor"), (1, "id", "test_engineering"),
                                 (1, "verified", 1), (1, "origin", "builtin"), (1, "level", 0),
                                 (2, "value", 0), (2, "value", 1.0000001), (2, "value", True),
                                 (2, "mandatory", "on"), (2, "op", "script"), (2, "unit", "m"),
                                 (2, "command", "write")]:
            doc = load(PROJECT)
            src = doc["sources"][0]
            e = src["entries"][0]
            (src,e,e["rule"])[area][key] = value
            with self.assertRaises(bridge.Invalid):
                review.project(doc, "d"*64)

    def test_no_rule_inference_from_text_or_values(self):
        for src in self.project["sources"]:
            src["entries"][0]["rule"]["key"] = "office_door_width_mm"
        audit = self.reload()
        self.assertEqual(audit.inspect()["RuleCount"], 0)
        with self.assertRaises(bridge.Invalid):
            verify(audit, select(audit))

    def test_redaction_and_no_side_effects(self):
        secret = "PRIVATE_TEXT"
        self.project["sources"][0]["entries"][0]["text"] = secret
        self.project["notes"] = [secret]
        self.report["Rows"][0].update(Reason=secret, PlanLabel=secret)
        audit = self.reload()
        with patch.object(Path, "open") as files, patch.object(socket,"socket") as net, \
             patch.object(subprocess, "Popen") as procs:
            raw = bridge.compact(verify(audit, select(audit))) + bridge.compact(audit.inspect())
            for op in (files, net, procs):
                op.assert_not_called()
        self.assertNotIn(secret, raw)
        self.assertNotIn("plan.dwg", raw)
        self.assertNotIn("window_width_mm:888", raw)

    def test_cli(self):
        p = process("inspect")
        self.assertEqual(p.returncode, 0, p.stderr)
        view = json.loads(p.stdout)
        self.assertEqual(view["RuleCount"], 3)
        self.assertTrue(all(not w["Confirmed"] for w in view["Template"]["Windows"]))
        p = process("check", "--scope", str(SCOPE))
        self.assertEqual(p.returncode, 4, p.stderr)
        self.assertEqual(json.loads(p.stdout)["State"], "fail")
        for args in (("--project",str(PROJECT),"inspect"),("check","--scope",str(SCOPE),"--scope",str(SCOPE)),
                     ("inspect","--offset","-1"),("check","--scope",str(PROJECT))):
            p=process(*args)
            self.assertEqual(p.returncode, 2)
            self.assertFalse(p.stdout)
            self.assertNotIn(str(PROJECT).encode(), p.stderr)

    def test_cli_pending_and_stale(self):
        with tempfile.TemporaryDirectory() as folder:
            path = Path(folder) / "temporary.json"
            self.scope["Windows"] = []
            path.write_text(bridge.compact(self.scope), encoding="utf-8")
            p = process("check", "--scope", str(path))
            self.assertEqual(p.returncode, 5)
            self.assertEqual(json.loads(p.stdout)["Issues"], ["empty_selection"])
            self.scope["Spec"]["Revision"] = "another"
            path.write_text(bridge.compact(self.scope), encoding="utf-8")
            p = process("check", "--scope", str(path))
            self.assertEqual(p.returncode, 3)
            self.assertEqual(json.loads(p.stdout)["Issues"], ["spec_changed"])


def verify_report(path):
    """Use synthetic constraints only. No assessment of the user's actual standards."""
    audit = assessment(report=path)
    result = verify(audit, select(audit))
    for track in ("Course", "Code"):
        for row in result[track]["Rows"]:
            item = audit.snapshot.rows[row["Row"]-1]
            if (item["Status"] != "current" or item["Stale"] or result["WarningCount"]
                    or row["Entry"] == "test_candidate") and row["Status"] != "pending":
                raise SystemExit("Unexpected decision from incomplete evidence.")
    print(bridge.compact(dict(Verified=True, SyntheticRules=True, Selected=result["Selected"],
                              Counts=dict(audit.snapshot.counts), Course=result["Course"]["Counts"],
                              Code=result["Code"]["Counts"])))


if __name__ == "__main__":
    if sys.argv[1:2] == ["--report"]:
        if len(sys.argv) != 3:
            raise SystemExit("Select one exported JSON report.")
        verify_report(sys.argv[2])
    else:
        unittest.main(verbosity=2)
