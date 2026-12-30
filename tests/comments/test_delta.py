"""Exercise projection delta review and its read-only MCP using local fixtures."""
from copy import deepcopy
from hashlib import sha256
import json
from pathlib import Path
import subprocess
import sys
import tempfile
import unittest

ROOT = Path(__file__).resolve().parents[2]
sys.path.insert(0, str(ROOT/"tools"/"set-comments"))
import delta


def encode(doc):
    return json.dumps(doc, separators=(",", ":"), ensure_ascii=False).encode()


def view():
    entries = []
    for i, name in enumerate(("plan.dwg", "elevation.dwg", "section.dwg"), 1):
        rows = [dict(h=h, type="LINE", layer="0", parts=[[0, i, 20, 3500, 300]]) for h in
                ("A1", "A2", "B2", "A3", "B3")]
        rows.append(dict(h="C1", type="TEXT", layer="X", text="HIDDEN", parts=[[4, 0, 0, 20, 0, "HIDDEN", 1, 0, 1]]))
        d = dict(format="dwg-context/1", name=name, unit="Millimeters", sha=str(i)*64,
                 trialBlock="format", layers=[dict(name="0"), dict(name="X", off=True)], rows=rows)
        entries.append(dict(version=1, drawing=d))
    return dict(format="plotnib/set-view/1", project="a"*64, code="p0002", drawings=entries)


def comment(doc, *pairs):
    notes = []
    for n, pair in enumerate(pairs, 1):
        targets = []
        for i, handle in pair:
            entry = doc["drawings"][i-1]
            d = entry["drawing"]
            targets.append(dict(sheet=d["name"], base=d["sha"], version=entry["version"], handles=[handle]))
        notes.append(dict(number=n, text="DO_NOT_SEND", targets=targets))
    return dict(format=delta.core.COMMENTS, project=doc["project"], code=doc["code"],
                snapshot=sha256(encode(doc)).hexdigest(), comments=notes)


class DeltaTests(unittest.TestCase):
    def setUp(self):
        temp = tempfile.TemporaryDirectory()
        self.addCleanup(temp.cleanup)
        self.root = Path(temp.name)
        self.a = view()
        self.b = dict(deepcopy(self.a), project="b"*64, code="p0003")
        self.first = self.b["drawings"][0]["drawing"]
        self.rows = self.first["rows"]

    def save(self, name, doc):
        path = self.root/(name+".json")
        path.write_bytes(doc if type(doc) is bytes else encode(doc))
        return str(path)

    def open(self, **kw):
        return delta.Delta(self.save("before", self.a), self.save("after", self.b), **kw)

    def test_real_frame_reuses_only_equal_bytes(self):
        self.rows[1]["parts"][0][1] += 5
        d = self.open()
        self.assertEqual(d.jobs, {("S1", "A2"): "changed"})
        self.assertIs(d.old.drawings["section.dwg"], d.new.drawings["section.dwg"])
        self.assertIs(d.old.drawings["plan.dwg"].rows["A1"], d.new.drawings["plan.dwg"].rows["A1"])
        self.assertIsNot(d.old.drawings["plan.dwg"].rows["A2"], d.new.drawings["plan.dwg"].rows["A2"])
        self.assertEqual(d.project_row.cache_info().currsize, 0)
        q = d.query("detail", dict(sheet="S1", handle="A2"))
        self.assertEqual(q["after"]["projection"]["sketch"][0][1], 6)
        self.assertEqual(q["changedFields"], ["parts"])
        self.assertEqual(q["after"]["trialBlock"], "format")
        self.assertEqual(d.project_row.cache_info().misses, 2)
        self.assertEqual(q, d.query("detail", dict(sheet="S1", handle="A2")))
        self.assertEqual(d.project_row.cache_info().hits, 2)
        with self.assertRaises(delta.Invalid):
            d.query("detail", dict(sheet="S2", handle="A2"))

    def test_deleted_added_same_handle_other_sheet_fallback_pretty(self):
        self.rows[0]["h"] = "D1"
        self.b["drawings"].reverse()
        self.b = json.dumps(self.b, indent=2).encode()
        d = self.open()
        self.assertEqual(d.jobs, {("S1", "A1"): "removed", ("S1", "D1"): "added"})
        self.assertIsNone(d.query("detail", dict(sheet="S1", handle="D1"))["before"]["projection"])
        self.assertIsNone(d.query("detail", dict(sheet="S1", handle="A1"))["after"]["projection"])
        self.assertEqual(d.query("list", dict(sheet="S1", limit=1))["nextOffset"], 1)
        self.assertEqual(d.query("list", dict(sheet="S1", offset=1))["items"][0]["handle"], "D1")
        self.assertEqual(d.query("list", dict(sheet="S2"))["total"], 0)
        self.assertNotIn("plan.dwg", str(d.query("summary", {})))

    def test_only_record_or_dwg_changed(self):
        self.first.update(sha="9"*64, trialBlock="structure")
        self.b["drawings"][0]["version"] += 1
        d = self.open(names=True)
        self.assertEqual(d.query("list", {})["items"], [])
        s = d.query("summary", {})["sheets"][0]
        self.assertEqual(s["name"], "plan.dwg")
        self.assertTrue(s["dwgChanged"] and s["trialRestrictionChanged"])

    def test_invalid_snapshots(self):
        wrong = deepcopy(self.b)
        wrong["drawings"][0]["drawing"]["name"] = "plan2.dwg"
        second = deepcopy(self.b)
        second["drawings"][0]["drawing"]["rows"][1]["h"] = "A1"
        raw = encode(self.b)
        for b in (wrong, second, dict(self.b, code="p0001"), dict(self.b, project=self.a["project"]),
                  raw.replace(b'"rows":', b'"rows":[],"rows":', 1), raw + b"}",
                  raw.replace(b'"version":1', b'"version":01', 1), raw.replace(b'"version":1', b'"version":0')):
            self.b = b
            with self.assertRaises(delta.Invalid):
                self.open()

    def test_units_layers_and_hidden_rows(self):
        self.first["layers"][0]["color"] = 1
        self.rows[-1]["text"] = "PRIVATE"
        d = self.open()
        self.assertEqual(len(d.jobs), 6)
        q = d.query("detail", dict(sheet="S1", handle="C1"))
        self.assertEqual(q["after"]["projection"], dict(visible=False))
        self.assertNotIn("PRIVATE", str(q))
        self.first["layers"][0].pop("color")
        self.first["unit"] = "Meters"
        self.assertEqual(len(self.open().jobs), 6)

    def test_comment_groups_transitive_cycle_and_privacy(self):
        packet = comment(self.a, ((1,"A2"), (2,"B3")), ((2,"B3"), (3,"A3")), ((3,"A3"), (1,"A2")))
        self.rows[1]["parts"][0][3] += 5
        d = self.open(comments=self.save("notes", packet))
        self.assertEqual(d.jobs, {("S1", "A2"): "changed", ("S2", "B3"): "related", ("S3", "A3"): "related"})
        self.assertEqual(d.query("summary", {})["pendingGroups"], 3)
        self.assertEqual(d.query("list", dict(group="C2", sheet="S2"))["items"][0]["handle"], "B3")
        with self.assertRaises(delta.Invalid):
            d.query("list", dict(group="C4"))
        self.assertNotIn("DO_NOT_SEND", str(d.query("list", {})))
        packet["comments"][0]["targets"][0]["handles"] = ["C1"]
        with self.assertRaises(delta.Invalid):
            self.open(comments=self.save("notes", packet))
        packet["snapshot"] = "b"*64
        with self.assertRaises(delta.Invalid):
            self.open(comments=self.save("notes", packet))

    def test_confirmed_link_historical_stale_and_changed(self):
        report = json.loads((ROOT/"tests"/"bridge"/"demo.json").read_bytes())
        report["Sheets"].append(dict(Key="section.dwg", Value="3"*64))
        d = self.open(links=self.save("windows", report))
        self.assertEqual(d.pending, {"W1", "W2"})
        self.assertNotIn(("S2", "B3"), d.jobs)
        self.rows[3]["parts"][0][1] += 450
        d = self.open(links=self.save("windows", report))
        self.assertEqual(d.jobs["S2", "B3"], "related")
        self.assertEqual(d.jobs["S1", "A3"], "changed")
        self.rows[3]["parts"][0][1] -= 450
        self.first["sha"] = "4"*64
        d = self.open(links=self.save("windows", report))
        self.assertEqual(d.jobs["S2", "B3"], "related")
        self.assertEqual(d.jobs["S1", "A3"], "related")
        report["Sheets"][0]["Value"] = "2"*64
        with self.assertRaises(delta.Invalid):
            self.open(links=self.save("windows", report))
        report["ProjectId"] = self.b["project"]
        with self.assertRaises(delta.Invalid):
            self.open(links=self.save("windows", report))

    def test_cli_and_mcp_whitelist(self):
        self.rows[1]["text"] = "C:\\Private\\HIDE"
        args = [sys.executable, "-I", "-B", "-X", "utf8", delta.__file__,
                "--before", self.save("before", self.a), "--after", self.save("after", self.b)]
        cli = json.loads(subprocess.check_output(args+["detail", "--sheet", "S1", "--handle", "A2"]))
        self.assertNotIn("HIDE", str(cli))
        pinned = subprocess.check_output(args+["--expect-delta", cli["delta"], "summary"])
        self.assertEqual(json.loads(pinned)["delta"], cli["delta"])
        wrong = subprocess.run(args+["--expect-delta", "0"*64, "summary"], capture_output=True)
        self.assertEqual((wrong.returncode, wrong.stdout), (2, b""))
        msgs = [dict(id=1, method="initialize", params=dict(protocolVersion=delta.core.PROTOCOL,
                capabilities={}, clientInfo=dict(name="test", version="1"))),
                dict(method="notifications/initialized"), dict(id=2, method="tools/list")]
        for action, kw in [("dwg_delta_detail", dict(sheet="S1", handle="A2")),
                           ("dwg_set_detail", {}), ("dwg_delta_summary", dict(path="private")),
                           ("dwg_delta_detail", dict(sheet="S1", handle="A1")),
                           ("dwg_delta_list", dict(offset=-1)), ("dwg_delta_list", dict(sheet="S1"))]:
            msgs.append(dict(id=len(msgs), method="tools/call", params=dict(name=action, arguments=kw)))
        wire = b"".join(encode(dict(m, jsonrpc="2.0"))+b"\n" for m in msgs)
        result = [json.loads(line) for line in subprocess.check_output(args+["serve"], input=wire).splitlines()]
        self.assertEqual([x["name"] for x in result[1]["result"]["tools"]],
                         ["dwg_delta_summary", "dwg_delta_list", "dwg_delta_detail"])
        self.assertEqual(json.loads(result[2]["result"]["content"][0]["text"]), cli)
        self.assertTrue(all(row["error"]["code"] == -32602 for row in result[3:-1]))
        self.assertEqual(json.loads(result[-1]["result"]["content"][0]["text"])["total"], 1)


if __name__ == "__main__":
    unittest.main()
