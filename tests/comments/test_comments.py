"""Offline tests with synthetic DWGCONTEXT projections. No CAD, browser, or network."""
from copy import deepcopy
from hashlib import sha256
from io import BytesIO
import json
import os
from pathlib import Path
import subprocess
import sys
import tempfile
import unittest

ROOT = Path(__file__).resolve().parents[2]
TOOLS = ROOT / "tools" / "set-comments"
sys.path.insert(0, str(TOOLS))
import comments as api


def encode(data):
    return json.dumps(data, ensure_ascii=False, separators=(",", ":")).encode("utf-8")


def row(h, **kw):
    q = dict(h=h, layer="门窗", type="LINE", parts=[[0, 3, 5, 1903, 5]], partial=False, locked=False,
             block=None, text=None, measure=None)
    return {**q, **kw}


def make():
    sheets = []
    targets = []
    for i, name in enumerate(("plan.dwg", "南立面.DWG"), 1):
        main = row("A", type="INSERT", block="C1" if i == 1 else "C1_E", placement=[3, 5, .75, 30],
                   parts=[[0, 3, 5, 1903, 5], [0, 3, 85, 1903, 85], [0, 953, 5, 953, 85]])
        secret = row("B", text="UNSELECTED", type="TEXT", parts=[[4, 0, 0, 220, 0, "UNSELECTED", 1, 0, 1]])
        hidden = row("C", layer="关闭")
        layers = [dict(name="门窗", color=1, off=False, locked=False, style="Continuous"),
                  dict(name="关闭", color=7, off=True, locked=False, style="Continuous")]
        d = dict(format="dwg-context/1", name=name, unit="Millimeters", sha=str(i) * 64,
                 layers=layers, selected=["B"], incomplete=0, rows=[main, secret, hidden])
        sheets.append(dict(drawing=d, version=i))
        targets.append(dict(sheet=name, version=i, base=d["sha"], handles=["A"]))
    snapshot = dict(format=api.VIEW, code="p0001", project="d" * 64, drawings=sheets)
    notes = dict(format=api.COMMENTS, project=snapshot["project"], code=snapshot["code"],
                 snapshot=sha256(encode(snapshot)).hexdigest(),
                 comments=[dict(number=1, text="核对窗宽\n并查看开启方向", targets=targets)])
    return snapshot, notes


def rpc(method, ident, **params):
    return dict(jsonrpc="2.0", method=method, id=ident, params=params)


INIT = rpc("initialize", 0, protocolVersion=api.PROTOCOL, clientInfo=dict(name="unit", version="1"),
           capabilities={})
READY = dict(jsonrpc="2.0", method="notifications/initialized")


class Comments(unittest.TestCase):
    def setUp(self):
        self.view, self.notes = make()
        self.comment = self.notes["comments"][0]
        self.target = self.comment["targets"][0]
        self.d = self.view["drawings"][0]["drawing"]

    def load(self):
        raw = encode(self.view)
        self.notes["snapshot"] = sha256(raw).hexdigest()
        return api.Snapshot(raw, encode(self.notes))

    def wrong(self, mapping, field, values):
        original = mapping[field]
        for v in values:
            with self.subTest(field=field, value=repr(v)[:48]):
                mapping[field] = v
                with self.assertRaises(api.Invalid):
                    self.load()
        mapping[field] = original

    def test_two_views_same_handle_selected_only(self):
        s = self.load()
        summary = s.query("summary", {})
        self.assertEqual(summary["comments"][0]["targets"], [dict(sheet="plan.dwg", count=1),
                                                               dict(sheet="南立面.DWG", count=1)])
        self.assertNotIn("objects", summary)
        out = s.query("detail", dict(number=1))
        self.assertEqual([(r["target"], r["h"], r["block"]) for r in out["objects"]],
                         [(1, "A", "C1"), (2, "A", "C1_E")])
        self.assertEqual([t["version"] for t in out["targets"]], [1, 2])
        self.assertEqual(out["objects"][0]["placement"], [3, 5, .75, 30])
        self.assertEqual(out["objects"][0]["sketch"][2], [0, 953, 5, 953, 85])
        self.assertEqual(out["text"], self.comment["text"])
        self.assertNotIn("UNSELECTED", api.compact([summary, out]))
        self.assertIsNone(out["nextOffset"])

    def test_strict_byte_binding(self):
        raw, notes = encode(self.view), encode(self.notes)
        for bad in (raw + b"\n", raw.replace(b":", b": ", 1), b"\xef\xbb\xbf" + raw):
            with self.assertRaises(api.Invalid):
                api.Snapshot(bad, notes)
        bom = b"\xef\xbb\xbf" + raw
        self.notes["snapshot"] = sha256(bom).hexdigest()
        with self.assertRaises(api.Invalid):
            api.Snapshot(bom, encode(self.notes))
        self.assertEqual(api.Snapshot(raw, notes).pin, sha256(raw).hexdigest())
        self.assertEqual(api.Snapshot(raw, b"\xef\xbb\xbf" + notes).pin, sha256(raw).hexdigest())

    def test_comments_form(self):
        self.wrong(self.notes, "format", ["", api.VIEW, "plotnib/set-comments/2", None])
        self.wrong(self.notes, "project", ["B" * 64, "a" * 64, {}, False])
        self.wrong(self.notes, "code", ["p0002", "P0001", "p0001\n", []])
        self.wrong(self.comment, "number", [0, 2, "1", True, 1.0])
        self.wrong(self.comment, "text", [False, "", " leading", "trailing ", "full　", "a\x00b", "x\ty", "a\rb",
                                          "x\x7fy", "x\x80y", "a\u202eb", "x\u2067y", "\ufeffx", "a\n", "🌲"*1001])
        self.comment["text"] = "🌲" * 1000
        self.assertEqual(self.load().query("detail", {"number": 1})["text"], self.comment["text"])
        self.wrong(self.notes, "comments", [None, [], [self.comment, self.comment], [self.comment]*61])
        self.wrong(self.comment, "targets", [False, [], [self.target, self.target], [self.target]*3])

    def test_target_identity(self):
        self.wrong(self.target, "version", [0, 2, "1", True, 1.0, None])
        self.wrong(self.target, "sheet", ["PLAN.DWG", "new.dwg", "南立面.DWG", "../plan.dwg", None, []])
        self.wrong(self.target, "base", ["2"*64, "A"*64, None])
        self.wrong(self.target, "handles", [[], [False], ["0"], ["a"], ["01"], ["A "], ["A\n"], ["A","A"],
                                            ["A","C"], ["B"]*129, ["D"], ["F"*17], "AB", [{}]])
        self.d["rows"][0] = row("A", parts=[], partial=True)
        with self.assertRaises(api.Invalid):
            self.load()

    def test_view_guards(self):
        self.wrong(self.view, "format", ["dwg-set/1", 1])
        self.wrong(self.view, "drawings", [[], self.view["drawings"]*5])
        self.wrong(self.view["drawings"][0], "version", [None, 0, True, 2**31, 1.0])
        self.wrong(self.d, "name", ["南立面.dwg", "noext", "/root/a.dwg", "path\\a.dwg", "C:a.dwg"])
        self.wrong(self.d, "sha", ["1"*63, "1"*64+"\n", False])
        self.wrong(self.d["layers"][0], "off", [True, "false", 0])
        self.wrong(self.d["layers"][1], "name", ["门窗", False])
        self.wrong(self.d["rows"][1], "h", ["a", "A", "0", "0B", "-1", False])
        self.wrong(self.d["rows"][1], "layer", ["Unknown", None])
        self.d["rows"][0]["h"] = "a"
        self.assertEqual(self.load().query("detail", dict(number=1))["objects"][0]["h"], "A")
        for code in ("p0", "p0000", "p0001\n", "p" + "1"*11):
            self.notes["code"] = self.view["code"] = code
            with self.assertRaises(api.Invalid):
                self.load()

    def test_extra_keys_even_if_unselected(self):
        for obj in (self.notes, self.comment, self.target, self.view, self.view["drawings"][0], self.d,
                    self.d["layers"][0], self.d["rows"][1]):
            obj["path"] = "private.dwg"
            with self.assertRaises(api.Invalid):
                self.load()
            del obj["path"]

    def test_duplicate_fields_and_malformed_json(self):
        raw = encode(self.view)
        original = encode(self.notes)
        for bad in (original.replace(b'"number":1', b'"number":1,"\\u006eumber":1'),
                    original.replace(b'"version":1', b'"version":1,"version":1'),
                    b'{"a":NaN}', b'{"a":1e999}', b'{"a":Infinity}', b'{"x":"\xff"}',
                    b'['*24 + b'0' + b']'*24, original.replace(b'"number":1', b'"number":true')):
            with self.assertRaises(api.Invalid):
                api.Snapshot(raw, bad)
        dup = raw.replace(b'"h":"A"', b'"h":"A","h":"A"')
        self.notes["snapshot"] = sha256(dup).hexdigest()
        with self.assertRaises(api.Invalid):
            api.Snapshot(dup, encode(self.notes))
        with self.assertRaises(api.Invalid):
            api.Snapshot(raw, original.replace('核对'.encode(), b'\\ud800'))

    def test_geometry_checks(self):
        r = self.d["rows"][0]
        self.wrong(r, "parts", [[[0, 1, 2]], [[True, 1, 2, 3]], [[1, 0, 0, -1]], [[2, 1, 2, 3, 4]],
                                [[5, 0, 0, 1, 2]], [[0, 0, 1e15, 1, 2]], [[0, 1, "1", 1, 1]],
                                [[4, 0, 0, 1, 2, False, 1, 1, 1]], [None], None])
        self.wrong(r, "placement", [[0, 0, 0, 0], [0, 0, -1, 0], [0, 0, 10, 361], [0, 0], {}])
        self.wrong(r, "type", ["TEXT", "LINE", None])
        self.wrong(r, "locked", ["true", 0])

    def test_projection_and_redaction(self):
        self.d["rows"][0] = row("A", type="TEXT", text="仅选中文字", partial=True, parts=[
            [0, -1.1234567, 2, 3, 4], [1, 0, 0, 5], [2, 1, 2, 3, 0, 3.1415926],
            [3, 1, 2, 3, 4, 5, 6, 7, 8], [4, 1, 2, 3, 4, "NESTED", 0, 0, 1],
            [0] + list(range(200))] + [[0,0,0,1,1]]*20)
        self.d["layers"][0]["locked"] = True
        detail = self.load().query("detail", dict(number=1))
        obj = detail["objects"][0]
        self.assertTrue(obj["partial"] and obj["locked"] and obj["truncated"])
        self.assertEqual(obj["text"], "仅选中文字")
        self.assertEqual(obj["sketch"][0], [0, -1.12346, 2, 3, 4])
        self.assertEqual(obj["sketch"][5], [0]+list(range(16)))
        self.assertEqual(len(obj["sketch"]), 8)
        self.assertNotIn("NESTED", api.compact(obj))
        for payload in ("C:\\private\\DO_NOT_SEND.docx", "//server/share/DO_NOT_SEND", "/tmp/DO_NOT_SEND",
                        "https://example.invalid/DO_NOT_SEND", "<script>DO_NOT_SEND</script>",
                        '(command "DO_NOT_SEND")'):
            self.comment["text"] = self.d["rows"][0]["text"] = payload
            s = self.load()
            for mode, args in (("summary", {}), ("detail", {"number": 1})):
                self.assertNotIn("DO_NOT_SEND", api.compact(s.query(mode, args)))

    def test_paging_and_byte_budget(self):
        ids = [format(i, "X") for i in range(1, 129)]
        for f in self.view["drawings"]:
            f["drawing"]["rows"] = [row(h, parts=[[0] + [112233445566.12345] * 40] * 10,
                                             text="中文" * 80) for h in ids]
        for target in self.comment["targets"]:
            target["handles"] = ids
        self.notes["comments"] = [dict(self.comment, number=i) for i in range(1, 61)]
        s = self.load()
        out = s.query("summary", {})
        self.assertEqual((out["total"], out["nextOffset"]), (60, 12))
        self.assertEqual(s.query("summary", {"offset": 59})["comments"][0]["number"], 60)
        index, result = 0, []
        while index is not None:
            page = s.query("detail", {"number": 60, "offset": index, "limit": 12})
            self.assertLessEqual(len(api.compact(page).encode("utf-8")), 16 * 1024)
            self.assertGreater(len(page["objects"]), 0)
            result.extend((r["target"], r["h"]) for r in page["objects"])
            index = page["nextOffset"]
        self.assertEqual(result, [(i,h) for i in (1,2) for h in ids])
        for invalid in ({}, {"number": True}, {"number": 0}, {"number": 61}, {"number": 1, "limit": 13},
                        {"number": 1, "offset": 256}, {"number": 1, "offset": False}, {"number": 1, "path": "out.json"}):
            with self.assertRaises(api.Invalid):
                s.query("detail", invalid)

    def test_read_boundaries(self):
        with tempfile.TemporaryDirectory() as name:
            folder = Path(name)
            doc = folder / "notes.json"
            doc.write_bytes(b"{}")
            self.assertEqual(api.read_once(str(doc), 2), b"{}")
            for item in (str(folder / "../notes.json"), "//server/file.json", "test.dwg"):
                with self.assertRaises(api.Invalid):
                    api.read_once(item, 1024)
            with doc.open("wb") as out:
                out.truncate(45 * api.MIB + 1)
            with self.assertRaises(api.Invalid):
                api.read_once(str(doc), 45 * api.MIB)
            with doc.open("wb") as out:
                out.truncate(api.MIB + 1)
            with self.assertRaises(api.Invalid):
                api.read_once(str(doc), api.MIB)
            if os.name != "nt":
                (folder/"link.json").symlink_to(doc)
                with self.assertRaises(api.Invalid):
                    api.read_once(str(folder/"link.json"), 2*api.MIB)
                os.mkfifo(folder/"pipe.json")
                with self.assertRaises(api.Invalid):
                    api.read_once(str(folder/"pipe.json"), 2*api.MIB)

    def test_session_pins_and_lazy_cache(self):
        with tempfile.TemporaryDirectory() as name:
            folder = Path(name)
            raw, notes = folder / "view.json", folder / "comments.json"
            raw.write_bytes(encode(self.view))
            notes.write_bytes(encode(self.notes))
            old = api.Snapshot.open(str(raw), str(notes))
            self.assertEqual(old.project_row.cache_info().currsize, 0)
            self.assertEqual(old.query("summary", {})["source"], "loaded")
            self.assertEqual(old.project_row.cache_info().misses, 0)
            args = dict(number=1)
            first = old.query("detail", args)
            self.assertEqual(first["commentsSha256"], sha256(notes.read_bytes()).hexdigest())
            self.assertEqual(old.project_row.cache_info()[:2], (0, 2))
            # Edits to either file never change the old session or warm a new one.
            self.d["rows"][0]["parts"][0][1] = 888
            self.d["sha"] = self.target["base"] = "b" * 64
            raw.write_bytes(encode(self.view))
            with self.assertRaises(api.Invalid):
                api.Snapshot.open(str(raw), str(notes))
            self.assertEqual(old.query("detail", args), first)
            self.assertEqual(old.project_row.cache_info()[:2], (2, 2))
            self.notes["snapshot"] = sha256(raw.read_bytes()).hexdigest()
            notes.write_bytes(encode(self.notes))
            fresh = api.Snapshot.open(str(raw), str(notes))
            new = fresh.query("detail", args)
            self.assertNotEqual(first["snapshot"], new["snapshot"])
            self.assertEqual(new["objects"][0]["sketch"][0][1], 888)
            self.assertEqual(fresh.project_row.cache_info()[:2], (0, 2))
            self.comment["text"] = "换一条意见"
            notes.write_bytes(encode(self.notes))
            change = api.Snapshot.open(str(raw), str(notes))
            self.assertEqual(fresh.pin, change.pin)
            self.assertNotEqual(fresh.notes_pin, change.notes_pin)
            self.assertEqual(change.project_row.cache_info().currsize, 0)
            self.assertNotEqual(change.query("detail", args)["text"], new["text"])
            raw.rename(folder / "offline-view.json")
            notes.rename(folder / "offline-notes.json")
            self.assertEqual(old.query("detail", args), first)
            self.assertEqual(fresh.query("detail", args), new)

    def test_cache_eviction_and_overlapping_targets(self):
        ids = [format(i, "X") for i in range(1, 130)]
        for record in self.view["drawings"]:
            record["drawing"]["rows"] = [row(h) for h in ids]
        for t in self.comment["targets"]:
            t["handles"] = ids[:128]
        self.notes["comments"].append(dict(number=2, text="同一选择与新图元",
                                            targets=[dict(self.target, handles=[ids[0], ids[-1]])]))
        s = self.load()
        at = 0
        while at is not None:
            reply = s.query("detail", dict(number=1, offset=at))
            at = reply["nextOffset"]
        self.assertEqual(s.project_row.cache_info(), (0, 256, 256, 256))
        s.query("detail", dict(number=2))
        self.assertEqual(s.project_row.cache_info(), (1, 257, 256, 256))
        s.query("detail", dict(number=1, limit=2))
        self.assertEqual(s.project_row.cache_info(), (2, 258, 256, 256))

    def test_neutral_escaped_punctuation(self):
        for token in ['"{}"', '["\\"]', '[]\\"{}', '\\\\', '\\n', 'x "']:
            self.comment["text"] = "开始" + token + "结束"
            self.assertEqual(self.load().comments[0]["text"], api.display(self.comment["text"], 1000))
        self.comment["text"] = "【" + "["*70 + "】"
        self.load()

    def test_child_process_measurements(self):
        with tempfile.TemporaryDirectory() as name:
            folder = Path(name)
            raw, notes = folder / "view.json", folder / "comments.json"
            raw.write_bytes(encode(self.view))
            notes.write_bytes(encode(self.notes))
            command = [sys.executable, "-I", "-B", "-X", "utf8", Path(__file__).with_name("cache_probe.py"),
                       "--snapshot", raw, "--comments", notes, "--repeat", "1"]
            run = subprocess.run(command, cwd=folder, capture_output=True, check=True, timeout=60)
            report = json.loads(run.stdout)
            self.assertEqual(report["source"], "loaded")
            self.assertTrue(report["responsesEqual"])
            self.assertEqual(report["snapshot"], sha256(raw.read_bytes()).hexdigest())
            self.assertEqual(report["commentsSha256"], sha256(notes.read_bytes()).hexdigest())
            self.assertNotIn(b"UNSELECTED", run.stdout)
            for channel, runs in (("cli", 4), ("mcp", 1)):
                data = report[channel]
                self.assertEqual(data["counts"]["fileReads"], 2 * runs)
                self.assertEqual(data["counts"]["snapshotDecodes"], runs)
                self.assertEqual(data["counts"]["commentsDecodes"], runs)
                self.assertEqual(data["counts"]["rpcDecodes"], 6 if channel == "mcp" else 0)
                self.assertEqual(data["summary"]["projectionHits"], [0, 0])
                self.assertEqual(data["summary"]["projectionMisses"], [0, 0])
                self.assertEqual(data["detail"]["projectionHits"], [0, 2 if channel == "mcp" else 0])
                self.assertEqual(data["detail"]["projectionMisses"], [2, 0 if channel == "mcp" else 2])
                self.assertGreater(data["detail"]["responseBytes"], 0)
                self.assertGreaterEqual(data["detail"]["firstMs"], 0)
            self.assertEqual({p.name for p in folder.iterdir()}, {"view.json", "comments.json"})

    def test_cli_errors_and_live_mcp(self):
        with tempfile.TemporaryDirectory() as name:
            folder = Path(name)
            raw, notes = folder / "snapshot.json", folder / "comments.json"
            raw.write_bytes(encode(self.view))
            notes.write_bytes(encode(self.notes))
            pins = raw.read_bytes(), notes.read_bytes()
            args = [sys.executable, "-I", "-B", "-X", "utf8", TOOLS / "comments.py",
                    "--snapshot", raw, "--comments", notes]

            def command(extra, data=b""):
                return subprocess.run([*args, *extra], input=data, capture_output=True, cwd=folder, timeout=15)

            summary = command(["summary"])
            self.assertEqual(summary.returncode, 0, summary.stderr)
            self.assertEqual(json.loads(summary.stdout)["total"], 1)
            result = command(["detail", "--number", "1", "--offset", "1", "--limit", "1"])
            self.assertEqual(result.returncode, 0, result.stderr)
            self.assertEqual(json.loads(result.stdout)["objects"][0]["block"], "C1_E")
            for extra in (["--snapshot", raw, "summary"], ["detail"], ["detail", "--number", "2"],
                          ["summary", "--path", "PRIVATE"], ["summary", "--limit", "0"]):
                bad = command(extra)
                self.assertEqual(bad.returncode, 2)
                self.assertEqual(bad.stdout, b"")
                self.assertNotIn(b"PRIVATE", bad.stderr)
                self.assertNotIn(b"Traceback", bad.stderr)
            lines = [INIT, READY, rpc("tools/list", 1),
                     rpc("tools/call", 2, name="dwg_set_detail", arguments={"number": 1})]
            result = command(["serve"], b"".join(encode(line)+b"\n" for line in lines))
            self.assertEqual(result.returncode, 0, result.stderr)
            replies = [json.loads(line) for line in result.stdout.splitlines()]
            self.assertEqual([m["id"] for m in replies], [0, 1, 2])
            detail = json.loads(replies[-1]["result"]["content"][0]["text"])
            self.assertEqual(detail, self.load().query("detail", {"number": 1}))
            self.assertEqual(pins, (raw.read_bytes(), notes.read_bytes()))
            self.assertEqual(set(folder.iterdir()), {raw, notes})
            raw.write_bytes(raw.read_bytes()+b"\n")
            changed = command(["serve"], encode(INIT)+b"\n")
            self.assertEqual(changed.returncode, 2)
            self.assertFalse(changed.stdout)

    def test_mcp_whitelist(self):
        snapshot = self.load()
        session = api.Session(snapshot)
        self.assertIn("error", session.respond(rpc("tools/list", 1)))
        self.assertIn("result", session.respond(INIT))
        self.assertIn("error", session.respond(rpc("tools/list", 2)))
        self.assertIsNone(session.respond(READY))
        tools = session.respond(rpc("tools/list", 3))["result"]["tools"]
        self.assertEqual([item["name"] for item in tools], ["dwg_set_summary", "dwg_set_detail"])
        self.assertTrue(all(t["annotations"]["readOnlyHint"] and not t["inputSchema"]["additionalProperties"]
                            for t in tools))
        for req in (rpc("tools/call", 4, name="read_file", arguments={"path": "PRIVATE"}),
                    rpc("tools/call", 5, name="dwg_set_detail", arguments={"number": 1, "path": "PRIVATE"}),
                    rpc("tools/call", 6, name="dwg_set_summary", arguments={"snapshot": "PRIVATE"}),
                    rpc("tools/call", 7, name="dwg_set_detail", arguments={"number": 1.0}),
                    rpc("resources/read", 8, uri="PRIVATE"), rpc("tools/list", 3), rpc("tools/list", True)):
            response = session.respond(req)
            self.assertIn("error", response)
            self.assertNotIn("PRIVATE", api.compact(response))
        req = rpc("tools/call", 9, name="dwg_set_summary")
        note = json.loads(session.respond(req)["result"]["content"][0]["text"])
        self.assertEqual(note, snapshot.query("summary", {}))

    def test_mcp_malformed_request_does_not_abort_next(self):
        wire = (b'{"jsonrpc":"2.0","method":"initialize","method":"ping","id":1}\n' +
                b"x" * (api.MAX_LINE + 24) + b"\n" + encode(INIT) + b"\n")
        stream = BytesIO()
        api.serve(self.load(), BytesIO(wire), stream)
        replies = [json.loads(m) for m in stream.getvalue().splitlines()]
        self.assertEqual([r["error"]["code"] for r in replies[:-1]], [-32700, -32600])
        self.assertIn("result", replies[-1])


if __name__ == "__main__":
    unittest.main()
