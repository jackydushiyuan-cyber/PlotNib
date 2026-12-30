"""Offline test of the selection-only CLI, MCP and packer. All drawings are synthetic."""
from copy import deepcopy
from hashlib import sha256
import json
from pathlib import Path
import runpy
import subprocess
import sys
import tempfile
import unittest


SCRIPT = Path(__file__).resolve().parents[2] / "tools" / "set-comments" / "selected.py"
api = runpy.run_path(str(SCRIPT))
core, pack, Selected = api["core"], api["pack"], api["Selected"]
CMD = [sys.executable, "-I", "-B", "-X", "utf8", str(SCRIPT)]


def digest(blob):
    return sha256(blob).hexdigest()


def raw(obj):
    return core.compact(obj).encode("utf-8")


def sources():
    names = ("首层 平面图.dwg", "立面.dwg", "UNPICKED_SHEET.dwg")
    sheets, targets = [], []
    for i, name in enumerate(names, 1):
        main = dict(h="a", type="INSERT", layer="门窗", block="C" + str(i),
                    placement=[100, 200, .9, -45], measure=1800.25, origin="DO_NOT_COPY_ORIGIN",
                    parts=[[0, 101.125875, i, 200, 0], [1, 80, 90, 5], [2, 90, 95, 6, 0, 1.4],
                           [3, *range(22)], [4, 102, 90, 2, 0, "NESTED_TEXT", 2, 0, 1]])
        label = dict(h="B", type="TEXT", layer="门窗", text="门窗\n编号" * 50, partial=True,
                     parts=[[4, 90, 92, 40, 0, "NESTED_TEXT", 4, 1, 2]])
        extra = dict(h="CAFE", type="TEXT", layer="其他", text="UNPICKED_LABEL",
                     parts=[[4, 987654321, 55, 25, 0, "UNPICKED_LABEL", 4, 0, 1]])
        path = dict(h="C", type="TEXT", layer="门窗", text="C:\\SECRET_FOLDER\\input.txt",
                    parts=[[4, 10, 12, 45, 0, "NESTED_TEXT", 4, 1, 2]])
        segments = [dict(h=f"{h:X}", type="LINE", layer="门窗", parts=[[0, 1, h, h + 10, 2]] * 9)
                    for h in range(16, 141)]
        drawing = dict(format="dwg-context/1", name=name, sha=str(i) * 64, unit="Millimeters",
                       selected=["CAFE"], layers=[dict(name="门窗", locked=True), dict(name="其他")],
                       rows=[main, label, extra, path, *segments])
        sheets.append(dict(drawing=drawing, version=i))
        targets.append(dict(sheet=name, version=i, base=drawing["sha"], handles=["A", "B", "C"]))
    view = dict(format=core.VIEW, project="b"*64, code="p0001", drawings=sheets)
    comments = [dict(number=n, text="核对分格\n" + "窗" * 90, targets=deepcopy(targets[:2]))
                for n in range(1, 16)]
    comments[0]["targets"][0]["handles"] += [f"{h:X}" for h in range(16, 141)]
    comments[1]["targets"].reverse()
    comments[2]["text"] = "查看 C:\\SECRET_FOLDER\\demo.dwg"
    notes = dict(format=core.COMMENTS, project=view["project"], code=view["code"],
                 snapshot=digest(raw(view)), comments=comments)
    return raw(view), raw(notes)


def offline(view, notes):
    # Leave the input directory before making any query, even for subprocess tests.
    with tempfile.TemporaryDirectory(prefix="本地 全图 ") as tmp:
        folder = Path(tmp)
        source, marks = folder / "不公开 快照.json", folder / "不公开 意见.json"
        source.write_bytes(view)
        marks.write_bytes(notes)
        data = pack(source, marks)
        assert str(folder).encode("utf-8") not in data
    assert not folder.exists()
    return data


def invoke(data, *args, pin=None, stdin=b"", success=True):
    with tempfile.TemporaryDirectory(prefix="只读 选区 ") as tmp:
        packet = Path(tmp) / "局部 中文.json"
        packet.write_bytes(data)
        (Path(tmp) / "comments.py").write_text("raise RuntimeError('unexpected import')\n",encoding="utf-8")
        instruction = CMD + ["--packet",str(packet),"--expect",digest(data) if pin is None else pin, *args]
        p = subprocess.run(instruction, cwd=tmp, input=stdin, capture_output=True, timeout=15)
        assert p.returncode == (0 if success else 2), p.stderr
        assert packet.read_bytes() == data
        assert str(tmp).encode("utf-8") not in p.stdout+p.stderr
        if success:
            assert not p.stderr
        else:
            assert not p.stdout and set(json.loads(p.stderr)) == {"error"}
        return p.stdout


class SelectionTest(unittest.TestCase):
    @classmethod
    def setUpClass(cls):
        cls.view, cls.notes = sources()
        cls.original = core.Snapshot(cls.view, cls.notes)
        cls.packet = offline(cls.view, cls.notes)

    def test_only_referenced_rows_and_fields(self):
        self.assertEqual(offline(self.view, self.notes), self.packet)
        for word in ("CAFE", "987654321", "NESTED_TEXT", "UNPICKED", "SECRET_FOLDER", "DO_NOT_COPY",
                     "不公开", "其他", "dwg-context/", "set-view/", '"parts":', '"rows":', '"layers":'):
            self.assertNotIn(word.encode(), self.packet)
        item = json.loads(self.packet)
        self.assertEqual(item["format"],"plotnib/set-selection/1")
        self.assertEqual([len(t["objects"]) for t in item["sheets"]],[128,3])
        self.assertEqual([t["objects"][0]["block"] for t in item["sheets"]],["C1","C2"])
        self.assertEqual(item["snapshot"],digest(self.view))
        self.assertEqual(item["commentsSha256"],digest(self.notes))

    def test_every_page_identical_to_original(self):
        selected = Selected(self.packet, digest(self.packet))
        for n in range(16):
            action = "detail" if n else "summary"
            args = {"number":n} if n else {}
            while True:
                source = self.original.query(action, args)
                self.assertEqual(raw(source), raw(selected.query(action, args)))
                if source["nextOffset"] is None:
                    break
                args["offset"] = source["nextOffset"]

    def test_inline_templates_are_optional_and_bound_to_the_reader(self):
        original = self.original.query("summary", {})
        for client in ("agy", "codex", "generic", "local-llm_2"):
            view = Selected(self.packet, digest(self.packet), client)
            self.assertEqual(view.query("summary", {}), original)
            for kind, field in (("edits", "changes"), ("reply", "replies")):
                args = {"template": kind}
                page = view.query("summary", args)
                self.assertEqual(page["template"], {
                    "format": "plotnib/set-" + kind + "/1", "snapshot": digest(self.view),
                    "commentsSha256": digest(self.notes), "client": client, field: []})
                self.assertIn(field, page["itemRules"])
                self.assertLessEqual(len(raw(page)), core.MAX_OUTPUT)
                self.assertEqual(invoke(self.packet, "--client", client, "summary", "--template", kind),
                                 raw(page) + b"\n")
                self.assertEqual({k:v for k,v in page.items() if k not in ("template","itemRules")}, original)
                self.assertNotIn(b"SECRET_FOLDER", raw(page))
                self.assertNotIn(b"UNPICKED", raw(page))
                page["template"][field].append("untrusted")
                self.assertEqual(view.query("summary", args)["template"][field], [])
            self.assertEqual(view.query("summary", {}), original)
            self.assertNotIn("template", view.query("detail", {"number": 1}))
        self.assertNotIn("template", core.tool("summary")["inputSchema"]["properties"])
        self.assertNotIn("template", core.tool("detail", "agy")["inputSchema"]["properties"])
        self.assertEqual(core.tool("summary", "codex")["inputSchema"]["properties"]["template"]["enum"],
                         ["edits", "reply"])

    def test_template_never_accepts_paths_or_a_client_override(self):
        view = Selected(self.packet, digest(self.packet), "agy")
        for client in ("", "both", "prototype", "constructor", "__proto__", "../model", "A", "3d", "x"*33,
                       "a\n", "x\\y", "a:b", True, 1, [], {}):
            with self.subTest(client=client), self.assertRaises(core.Invalid):
                Selected(self.packet, digest(self.packet), client)
            self.assertNotIn("template", core.tool("summary", client)["inputSchema"]["properties"])
        for client in ("both", "constructor", "../model"):
            invoke(self.packet, "--client", client, "summary", "--template", "reply", success=False)
        for bad in ["", "Edits", "reply.json", "../edits", "codex", True, None, {}, []]:
            with self.assertRaises(core.Invalid):
                view.query("summary", dict(template=bad))
        for kind,args in [("summary", dict(template="edits",client="codex")),
                          ("summary", dict(template="reply",path="private")),
                          ("detail", dict(template="edits",number=1))]:
            with self.assertRaises(core.Invalid):
                view.query(kind,args)
        for unbound in (self.original, Selected(self.packet, digest(self.packet))):
            with self.assertRaises(core.Invalid):
                unbound.query("summary", dict(template="edits"))
        invoke(self.packet, "summary", "--template", "edits", success=False)
        invoke(self.packet, "--client", "agy", "--client", "codex", "summary", success=False)
        invoke(self.packet, "--client", "agy", "summary", "--template", "edits", "--template", "reply", success=False)
        invoke(self.packet, "--client", "codex", "summary", "--template", "../x", success=False)

    def test_disconnect_and_isolated_cli(self):
        for args, cmd, params in [
                (["summary"],"summary",{}),
                (["detail","--number","1","--offset","127","--limit","3"],"detail",dict(number=1,offset=127,limit=3))]:
            self.assertEqual(invoke(self.packet,*args), raw(self.original.query(cmd,params))+b"\n")

    def test_mcp_and_no_other_file_arguments(self):
        def msg(ident, method, **params):
            return dict(jsonrpc="2.0", id=ident, method=method,params=params)
        requests = [
            msg(1,"initialize",protocolVersion=core.PROTOCOL,capabilities={},clientInfo=dict(name="test",version="1")),
            dict(jsonrpc="2.0",method="notifications/initialized"),
            msg(2,"tools/list"),
            msg(3,"tools/call",name="dwg_set_summary",arguments={}),
            msg(4,"tools/call",name="dwg_set_detail",arguments={"number":2}),
            msg(5,"tools/call",name="dwg_set_detail",arguments={"number":1,"packet":"other.json"}),
            msg(6,"tools/call",name="dwg_set_summary",arguments={"path":"view.json"}),
            msg(7,"tools/call",name="dwg_write",arguments={}),
            msg(8,"tools/call",name="dwg_set_detail",arguments={"number":2}),
        ]
        out=invoke(self.packet,"serve", stdin=b"".join(raw(q)+b"\n" for q in requests))
        replies={r["id"]:r for r in map(json.loads,out.splitlines())}
        tools=replies[2]["result"]["tools"]
        self.assertEqual(tools,[core.tool("summary"),core.tool("detail")])
        for i, action, args in ((3,"summary",{}),(4,"detail",{"number":2})):
            self.assertEqual(replies[i]["result"]["content"][0]["text"], core.compact(self.original.query(action,args)))
        for i in (5,6,7):
            self.assertEqual(replies[i]["error"]["code"],-32602)
        self.assertEqual(replies[4]["result"],replies[8]["result"])

    def test_no_hash_bypass_or_source_flags(self):
        invoke(self.packet+b"\n","summary",pin=digest(self.packet),success=False)
        invoke(self.packet,"serve",pin="x"*64,success=False)
        invoke(self.packet,"--packet","other.json","summary",success=False)
        invoke(self.packet,"--expect",digest(self.packet),"summary",success=False)
        invoke(self.packet,"--snapshot","other.json","summary",success=False)
        invoke(self.packet,"detail","--number","0",success=False)

    def test_source_binding_and_hidden_rows(self):
        with self.assertRaises(core.Invalid):
            offline(self.view + b"\n", self.notes)
        v,n = json.loads(self.view),json.loads(self.notes)
        v["drawings"][0]["drawing"]["layers"][0]["off"] = True
        n["snapshot"] = digest(raw(v))
        with self.assertRaises(core.Invalid):
            offline(raw(v),raw(n))

    def test_structural_corruption_even_if_repinned(self):
        for bad in [b"{}",b"\xff",b'{"code":"p0001",'+self.packet[1:],
                    b"["*32+b"]"*32,self.view,self.notes,self.packet+b"x"]:
            with self.assertRaises(core.Invalid):
                Selected(bad, digest(bad))

        def mutate(key, value, where="row"):
            obj = json.loads(self.packet)
            sheet = obj["sheets"][0]
            target = obj["comments"][0]["targets"][0]
            node = {"row":sheet["objects"][0],"sheet":sheet,"target":target,
                    "comment":obj["comments"][0],"root":obj}[where]
            node[key] = value
            b = raw(obj)
            with self.subTest(key=key,where=where), self.assertRaises(core.Invalid):
                Selected(b,digest(b))
        for k,v in (("type",123),("extra",42),("origin","X"),("h","CAFE"),("h","B"),("h","a"),("h",[]),
                    ("locked",1), ("text",r"C:\secret.txt"),("block","a"*122),("placement",[1,2,0,1]),
                    ("measure",True),("truncated",False),("sketch",[]),("sketch",[[1,1,2,-1]]),
                    ("sketch", [[0,1,2,3,4]]*9),("sketch", [[0,1,2,3,4.123456]]),
                    ("sketch", [[3,*range(18)]]),("sketch",[[4,0,0,5,0,"secret",0,1,1]])):
            mutate(k,v)
        for where,k,v in (("target","sheet","missing.dwg"),("target","base","0"*64),("target","version",True),
                          ("target","handles",["A","A"]),("sheet","sheet","../bad.dwg"),("sheet","objects",[]),
                          ("sheet","unit","  "),("sheet","unit","\u3000"),("sheet","unit","\xa0"),
                          ("sheet","version",2),("root","format","plotnib/set-view/1"),
                          ("root","path","input.json"),("root","commentsSha256","x"*64),
                          ("comment","text","<script>"),("comment","number",False)):
            mutate(k,v,where)

    def test_real_oversize_projection_is_rejected_without_dropping_objects(self):
        view, notes = json.loads(self.view),json.loads(self.notes)
        sheet = view["drawings"][0]["drawing"]
        one = [0,*range(12345678912340,12345678912356)]
        sheet["rows"] = []
        notes["comments"] = []
        for i in range(20):
            handles = [f"{i*128+j:X}" for j in range(1,129)]
            sheet["rows"].extend(dict(h=h,type="LINE",layer="门窗",parts=[one]*8) for h in handles)
            target = dict(sheet=sheet["name"],version=1,base=sheet["sha"],handles=handles)
            notes["comments"].append(dict(number=i+1,text="多选",targets=[target]))
        view_bytes = raw(view)
        notes["snapshot"] = digest(view_bytes)
        self.assertLess(len(view_bytes),45*core.MIB)
        with self.assertRaisesRegex(core.Invalid,"4 MiB"):
            offline(view_bytes,raw(notes))
        large = self.packet.ljust(api["MAX_PACKET"]+1)
        with self.assertRaisesRegex(core.Invalid,"4 MiB"):
            Selected(large,digest(large))


if __name__ == "__main__":
    unittest.main()
