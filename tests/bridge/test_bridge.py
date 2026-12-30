"""Offline acceptance tests. Synthetic fixtures only. No AutoCAD, network, or model."""
import hashlib
import importlib.util
import io
import json
import os
from pathlib import Path
import socket
import subprocess
import sys
import tempfile
import unittest
from unittest.mock import patch

HERE = Path(__file__).resolve().parent
SCRIPT = HERE.parents[1] / "tools" / "window-review" / "bridge.py"
DEMO = HERE / "demo.json"
spec = importlib.util.spec_from_file_location("bridge", SCRIPT)
bridge = importlib.util.module_from_spec(spec)
spec.loader.exec_module(bridge)


def sample():
    return json.loads(DEMO.read_bytes())


def candidate():
    obj = sample()
    row = obj["Rows"][2]
    row.update(Status="exact", Link=None, OldPlan=None, OldFront=None)
    obj.update(Mode="suggestions", LinkHead="", Rows=[row])
    return obj


def request(n, method, **params):
    return dict(jsonrpc="2.0", id=n, method=method, params=params)


def handshake(version=bridge.PROTOCOL):
    return [
        request(1, "initialize", protocolVersion=version, capabilities={}, clientInfo={"name":"fixture", "version":"1"}),
        dict(jsonrpc="2.0", method="notifications/initialized"),
    ]


def tool(n, action, **kw):
    return request(n, "tools/call", name=bridge.PREFIX + action, arguments=kw)


def rpc_input(messages):
    return b"".join((v if isinstance(v, bytes) else bridge.compact(v).encode()) + b"\n" for v in messages)


def process(*args, path=DEMO, stdin=b""):
    return subprocess.run([sys.executable, "-I", "-B", "-X", "utf8", str(SCRIPT), "--report", str(path), *args],
                          input=stdin, capture_output=True, timeout=15)


class Inputs(unittest.TestCase):
    def bad(self, obj):
        with self.assertRaises(bridge.Invalid):
            bridge.validate(obj)

    def test_format_and_baseline(self):
        bridge.validate(sample())
        bridge.validate(candidate())
        for field in bridge.TOP:
            altered = sample()
            del altered[field]
            self.bad(altered)
        for key,value in (("ReadOnly",1),("ReadOnly",False),("Format","wrong"),("Code","p0000"),
                          ("ProjectId","a"*63),("ProjectId",[]),("LinkHead",""),("LinkHead",None),
                          ("Mode",[]),("Mode","save"),("Rows",None),("Sheets",["bad"]),
                          ("Warnings",[False]),("Unexpected",True)):
            altered = sample()
            altered[key] = value
            self.bad(altered)

    def test_unknown_divisions_and_unsupported(self):
        obj = candidate()
        row = obj["Rows"][0]
        row["Plan"]["Divisions"] = None
        self.bad(obj)
        row["Status"] = "boundary"
        bridge.validate(obj)
        row["Front"]["Right"] += 50
        self.bad(obj)
        row["Status"] = "review"
        bridge.validate(obj)
        row.update(PlanHandle=None,Plan=None,PlanAxis=None,Status="unmatched")
        bridge.validate(obj)
        row["Status"] = "unsupported"
        self.bad(obj)
        row["Front"] = None
        bridge.validate(obj)
        row.update(FrontHandle=None)
        self.bad(obj)
        obj = sample()
        r = obj["Rows"][0]
        r.update(Status="unsupported",Scope=None,OldPlan=None,OldFront=None,
                 Plan=None,Front=None,PlanAxis=None,FrontAxis=None)
        bridge.validate(obj)

    def test_legacy_and_inherited(self):
        obj = sample()
        obj["Rows"] = [obj["Rows"][1]]
        obj["LinkHead"] = ""
        bridge.validate(obj)
        obj["Rows"][0]["SourceHeadId"] = None
        self.bad(obj)
        obj = candidate()
        for field in bridge.EXTRA:
            del obj["Rows"][0][field]
        bridge.validate(obj)
        obj = sample()
        obj.update(Rows=[],Sheets=[],Warnings=["none"],LinkHead="")
        bridge.validate(obj)

    def test_sheet_names_and_pair_uniqueness(self):
        for bad in ["..\\path.dwg", "bad/file.dwg", ".dwg", "CON.dwg", "foo:bar.dwg", "//host/a.dwg",
                    "name.dwg\n", "name.\u2028dwg", "a"*180+".dwg", "\udc00.dwg", "x.json"]:
            obj = sample()
            obj["Sheets"][0]["Key"] = bad
            for row in obj["Rows"]:
                row["PlanName"] = bad
            self.bad(obj)
        obj = sample()
        obj["Sheets"].append({"Key":"PLAN.dwg","Value":"a"*64})
        self.bad(obj)
        obj = sample()
        obj["Rows"][1]["PlanHandle"] = obj["Rows"][0]["PlanHandle"]
        self.bad(obj)
        obj = sample()
        obj["Rows"][1]["Link"] = obj["Rows"][0]["Link"]
        self.bad(obj)

    def test_sheet_keys_are_exact_across_unicode_versions(self):
        # The CAD host can keep these pairs distinct. Never resolve a row by
        # lowercasing it, normalising Unicode, or guessing from the handle.
        for p,f in [("ß","SS"),("σ","ς"),("ı","I"),("ſ","S"),("\u019b","\ua7dc"),
                    ("\u10d0","\u1c90"),("\U00010428","\U00010400"),("é","e\u0301"),
                    ("\U00010428"*88,"\U00010400"*88)]:
            with self.subTest(names=(p,f)):
                obj = sample()
                plan,front = p+".dwg", f+".dwg"
                obj["Sheets"][0]["Key"],obj["Sheets"][1]["Key"] = plan,front
                for row in obj["Rows"]:
                    row.update(PlanName=plan,FrontName=front)
                aliases,hashes = bridge.validate(obj)
                self.assertEqual(aliases,{plan:"S1",front:"S2"})
                self.assertEqual((hashes[aliases[plan]],hashes[aliases[front]]),("1"*64,"2"*64))
                obj["Rows"][0]["PlanName"] = p+".DWG"
                self.bad(obj)
                obj["Rows"][0]["PlanName"] = plan
                obj["Sheets"].append({"Key":p+".DWG","Value":"3"*64})
                self.bad(obj)
        for name in ["PLaN.dwg","plan.DWG","ƛ.dwg"]:
            obj = sample()
            obj["Rows"][0]["PlanName"] = name
            self.bad(obj)
        for name in ["\U00010400"*89+".dwg","示\u202e例.dwg","x\u2066.dwg","\ufeffx.dwg"]:
            obj = sample()
            obj["Sheets"].append({"Key":name,"Value":"3"*64})
            self.bad(obj)

    def test_status_changes(self):
        obj = sample()
        r = obj["Rows"][0]
        r["Status"] = "current"
        self.bad(obj)
        r.update(Status="drift", Front=r["OldFront"])
        bridge.validate(obj)
        r.update(Status="recheck", Front=r["Plan"])
        bridge.validate(obj)
        r.update(Status="current", Stale=False)
        self.bad(obj)
        r.update(Status="missing", Front=None)
        bridge.validate(obj)
        obj = candidate()
        obj["Rows"][0]["Front"]["Right"] += 200
        self.bad(obj)
        obj["Rows"][0]["Status"] = "review"
        bridge.validate(obj)
        obj["Rows"][0]["Front"]["Right"] += 101
        self.bad(obj)

    def test_both_edges_and_width_are_required(self):
        for left, right in ((0.009, 1500.018), (0.009, 1499.991)):
            preview = candidate()
            r = preview["Rows"][0]
            r["Plan"].update(Left=0, Right=1500)
            r["Front"].update(Left=left, Right=right)
            self.bad(preview)
            r["Status"] = "review"
            bridge.validate(preview)
            r["Plan"]["Divisions"] = None
            bridge.validate(preview)
            r["Status"] = "boundary"
            self.bad(preview)
            links = sample()
            row = links["Rows"][2]
            for key in ("Plan", "OldPlan"):
                row[key].update(Left=0, Right=1500)
            for key in ("Front", "OldFront"):
                row[key].update(Left=left, Right=right)
            self.bad(links)
            row["Status"] = "drift"
            bridge.validate(links)
        # Do not shrink the existing coarse candidate radius on width alone.
        preview = candidate()
        r = preview["Rows"][0]
        r.update(Status="review")
        r["Front"]["Left"] -= 200
        r["Front"]["Right"] += 200
        bridge.validate(preview)
        r.update(Status="exact")
        r["Plan"].update(Left=0, Right=.125)
        r["Front"].update(Left=.01, Right=.125)
        bridge.validate(preview)

    def test_only_right_edge_crosses_both_change_thresholds(self):
        obj = sample()
        row = obj["Rows"][2]
        for k, sign in (("Plan", 1), ("Front", -1)):
            row[k]["Left"] += sign * .009
            row[k]["Right"] += sign * .018
        row["Status"] = "drift"
        self.bad(obj)
        row["Status"] = "conflict"
        bridge.validate(obj)

    def test_known_divisions_disagree_with_unknown_history(self):
        obj = sample()
        row = obj["Rows"][2]
        row["OldPlan"]["Divisions"] = None
        row["Plan"]["Divisions"] = [.3]
        row["Front"]["Divisions"] = [.7]
        row["Status"] = "boundary"
        self.bad(obj)
        row["Status"] = "drift"
        bridge.validate(obj)
        row.update(Stale=True)
        bridge.validate(obj)
        row["Front"]["Divisions"] = [.3]
        row["Status"] = "recheck"
        bridge.validate(obj)
        row.update(Status="boundary", Stale=False)
        bridge.validate(obj)
        row["Front"]["Divisions"] = [.7]
        row["Plan"]["Right"] += 50
        row["Front"]["Right"] += 70
        row["Status"] = "conflict"
        bridge.validate(obj)

    def test_invalid_row_types_extents_and_limits(self):
        for key,val in (("Status","apply"),("PlanHandle","0"),("FrontHandle","a1"),("Stale","true"),
                        ("PlanHandle","F"*17),("PlanName","unknown.dwg"),("SourceHeadId","f"*64),
                        ("Reason","x"*4097),("Scope","a"*65),("PlanLabel",{}),("Injected","x")):
            obj = sample()
            obj["Rows"][0][key] = val
            self.bad(obj)
        for key,val in (("Left",True),("Right",float("nan")),("Left",float("-inf")),("Right",1e12),
                        ("Left",3300),("Divisions",[.7,.5]),("Divisions",[0]),
                        ("Divisions",[.4,.4]),("Divisions",[1]),("Divisions",[False]),
                        ("Divisions",[i/100 for i in range(1,66)]),("Divisions","unknown")):
            obj = sample()
            obj["Rows"][0]["Plan"][key] = val
            self.bad(obj)
        for key,val in (("X",1e12),("Y",False),("Degrees",361)):
            obj = sample()
            obj["Rows"][0]["FrontAxis"][key] = val
            self.bad(obj)
        for key,count in (("Rows",bridge.MAX_ROWS+1),("Sheets",501),("Warnings",1025)):
            obj = sample()
            obj[key] = [None] * count
            self.bad(obj)

    def test_invalid_json(self):
        quoted = {"text": '"\\"' + "[]{}" * 50 + "\u6587\u5b57"}
        self.assertEqual(bridge.parse(bridge.compact(quoted).encode("utf-8")), quoted)
        for raw in (b'{"x":0,"x":1}', b'{"x":0,"\\u0078":1}', b'1e400', b'NaN', b'-Infinity',
                    b'9'*100, b'\xff', b'{} {}', b'['*2500+b']'*2500, b'['*500001):
            with self.assertRaises(bridge.Invalid):
                bridge.parse(raw)

    def test_guard_file_and_hash(self):
        with tempfile.TemporaryDirectory() as d:
            folder=Path(d)
            path=folder/"windows-p0002-0000000000000000.json"
            path.write_bytes(DEMO.read_bytes())
            with self.assertRaises(bridge.Invalid):
                bridge.Snapshot(str(path))
            with path.open("wb") as stream:
                stream.truncate(bridge.MAX_FILE+1)
            with self.assertRaises(bridge.Invalid):
                bridge.Snapshot(str(path))
            ref=folder/"not-file.json"
            ref.mkdir()
            with self.assertRaises(bridge.Invalid):
                bridge.Snapshot(str(ref))
        for path in ("//server/read.json", "\\\\box\\share\\a.json", "../sample.json", "x.dwg"):
            with self.assertRaises(bridge.Invalid):
                bridge.Snapshot(path)
        pin = hashlib.sha256(DEMO.read_bytes()).hexdigest()
        bridge.Snapshot(str(DEMO), pin)
        with self.assertRaises(bridge.Invalid):
            bridge.Snapshot(str(DEMO), "a"*64)

    def test_link_refused(self):
        with patch.object(bridge.stat,"S_ISLNK",return_value=True), patch.object(os,"open") as op:
            with self.assertRaises(bridge.Invalid):
                bridge.Snapshot(str(DEMO))
            op.assert_not_called()


class Query(unittest.TestCase):
    def setUp(self):
        self.snap = bridge.Snapshot(str(DEMO))

    def test_overview_conflicts_and_pending(self):
        result = self.snap.query("summary",{})
        self.assertEqual((result["Total"],result["Pending"],result["Inherited"],result["Stale"]),(3,2,1,1))
        self.assertTrue(result["ReadOnly"])
        self.assertEqual(result["Baseline"]["Sheets"],{"S1":"1"*64,"S2":"2"*64})
        changes = self.snap.query("list",{"status":"conflict"})
        self.assertEqual(changes["Total"],1)
        row = changes["Rows"][0]
        self.assertEqual([row[k]["Current"]["Width"] for k in ("Plan","Front")],[1800,1700])
        self.assertEqual([row[k]["Baseline"]["Width"] for k in ("Plan","Front")],[1500,1500])
        self.assertEqual(self.snap.query("list",{"status":"pending"})["Total"],2)

    def test_locate_uses_sheet_and_handle(self):
        for symbol,handle,n in (("S1","a1",1),("S2","A1",1),("S1","B2",0),("S2","B2",1)):
            result=self.snap.query("locate",dict(sheet=symbol,handle=handle))
            self.assertEqual(result["Total"],n)
            self.assertTrue(result["Baseline"]["Sheets"])
        row=self.snap.query("locate",dict(sheet="S2",handle="B2"))["Rows"][0]
        self.assertIsNone(row["Plan"]["Current"]["Divisions"])
        self.assertTrue(row["Inherited"])
        self.assertEqual(row["SourceHeadId"],"d"*64)

    def test_bounded_tasks(self):
        a=self.snap.query("tasks",{"limit":1})
        b=self.snap.query("tasks",{"offset":a["NextOffset"]})
        self.assertEqual(a["Total"],2)
        self.assertIsNone(b["NextOffset"])
        self.assertEqual(b["Tasks"][0]["Status"],"boundary")
        self.assertTrue(a["Tasks"][0]["VerifyIdentityFirst"])
        self.assertTrue(a["ConfirmInCad"] and a["RecheckBaseline"])
        self.assertNotIn("Axis",a["Tasks"][0]["Plan"])
        self.assertEqual(a["Baseline"]["ProjectId"],"a"*64)
        self.assertEqual(a["Baseline"]["LinkHead"],"b"*64)
        self.assertEqual(a["Baseline"]["ReportSha256"],hashlib.sha256(DEMO.read_bytes()).hexdigest())

    def test_bad_tool_arguments(self):
        for cmd,args in (("tasks",{"limit":6}),("list",{"limit":True}),("list",{"limit":0}),
                         ("tasks",{"status":"current"}),("list",{"offset":-1}),("tasks",{"offset":1.5}),
                         ("summary",{"path":"other.json"}),("summary",{"expectedSha256":"b"*64}),
                         ("locate",{"sheet":"S3","handle":"A1"}),("locate",{"sheet":"S1","handle":"../../x"}),
                         ("locate",{"sheet":"S1"}),("list",{"status":[]}),("edit",{})):
            with self.assertRaises(bridge.Invalid):
                self.snap.query(cmd,args)

    def test_injection_and_empty_pagination(self):
        with tempfile.TemporaryDirectory() as temp:
            file=Path(temp)/"demo.json"
            obj=candidate()
            tag="PRIVATE_DO_NOT_FORWARD"
            obj["Sheets"][0]["Key"]=tag+".dwg"
            obj["Rows"][0].update(PlanName=tag+".dwg",PlanLabel=tag,Scope=tag,Reason=tag)
            obj["Warnings"]=[tag]
            file.write_text(json.dumps(obj),encoding="utf-8")
            s=bridge.Snapshot(str(file))
            file.write_bytes(b'{}')
            for cmd,arguments in [("summary",{}),("list",{}),("tasks",{}),("locate",{"sheet":"S1","handle":"A3"})]:
                output=s.query(cmd,arguments)
                self.assertNotIn(tag,bridge.compact(output))
                self.assertEqual(output["WarningCount"],1)
            obj=sample()
            obj.update(Rows=[],Sheets=[],Warnings=["empty"],LinkHead="")
            file.write_text(json.dumps(obj),encoding="utf-8")
            empty=bridge.Snapshot(str(file)).query("tasks",{})
            self.assertEqual(empty["Tasks"],[])
            self.assertIsNone(empty["NextOffset"])

    def test_no_file_network_or_process_after_open(self):
        with patch.object(os, "open") as opened, patch.object(Path,"open") as files, \
             patch.object(socket,"socket") as sockets, patch.object(subprocess,"Popen") as procs:
            req=rpc_input(handshake()+[tool(2,"summary"),tool(3,"list"),tool(4,"tasks"),
                                        tool(5,"locate",sheet="S2",handle="B3")])
            output=io.BytesIO()
            bridge.serve(self.snap,io.BytesIO(req),output)
            self.assertEqual(len(output.getvalue().splitlines()),5)
            for obj in (opened,files,sockets,procs):
                obj.assert_not_called()

    def test_cli_and_no_repeated_path(self):
        good=process("list","--status","conflict")
        self.assertEqual(good.returncode,0,good.stderr)
        self.assertEqual(json.loads(good.stdout)["Total"],1)
        self.assertFalse(good.stderr)
        for args in (("--report",str(DEMO),"summary"),("tasks","--limit","5000"),
                     ("--expect-sha","0"*64,"--expect-sha",self.snap.digest,"summary"),
                     ("--expect-sha","0"*64,"summary"),("list","--out","x.dwg")):
            bad=process(*args)
            self.assertEqual(bad.returncode,2)
            self.assertFalse(bad.stdout)
            self.assertNotIn(str(DEMO).encode(),bad.stderr)


class Stdio(unittest.TestCase):
    def setUp(self):
        self.snap=bridge.Snapshot(str(DEMO))

    def send(self, messages):
        output=io.BytesIO()
        bridge.serve(self.snap,io.BytesIO(rpc_input(messages)),output)
        return [json.loads(line) for line in output.getvalue().splitlines()]

    def test_child_stdio_and_eof(self):
        messages=handshake()+[request(2,"ping"),request(3,"tools/list"),
                              tool("s","summary"),tool(5,"list",status="conflict"),
                              tool(6,"locate",sheet="S1",handle="A2"),tool(7,"tasks",limit=1)]
        proc=process("mcp",stdin=rpc_input(messages))
        self.assertEqual(proc.returncode,0,proc.stderr)
        self.assertFalse(proc.stderr)
        replies=[json.loads(line) for line in proc.stdout.splitlines()]
        self.assertEqual([x["id"] for x in replies],[1,2,3,"s",5,6,7])
        self.assertEqual(replies[0]["result"]["protocolVersion"],bridge.PROTOCOL)
        self.assertEqual(replies[1]["result"],{})
        tools=replies[2]["result"]["tools"]
        self.assertEqual(len(tools),4)
        for fn in tools:
            self.assertFalse(fn["inputSchema"]["additionalProperties"])
            self.assertTrue(fn["annotations"]["readOnlyHint"])
            self.assertFalse(fn["annotations"]["openWorldHint"])
            self.assertNotIn("path",fn["inputSchema"]["properties"])
        for msg in replies[3:]:
            result=msg["result"]
            self.assertFalse(result["isError"])
            self.assertEqual(result["structuredContent"],json.loads(result["content"][0]["text"]))
            self.assertNotIn("plan.dwg",bridge.compact(msg))

    def test_state_and_id_guards(self):
        init,ready=handshake("unknown")
        values=self.send([request(0,"tools/list"),init,request(2,"tools/list"),ready,request(3,"tools/list"),
                          request(3,"tools/list"),request(4,"unsupported"),request(None,"ping"),request(True,"ping"),
                          {"jsonrpc":"2.0","method":"notifications/cancelled"},
                          {"jsonrpc":"2.0","id":5,"result":{}}])
        self.assertEqual(len(values),8)
        self.assertEqual(values[0]["error"]["code"],-32002)
        self.assertEqual(values[1]["result"]["protocolVersion"],bridge.PROTOCOL)
        self.assertEqual(values[2]["error"]["code"],-32002)
        self.assertEqual([msg["error"]["code"] for msg in values[4:]],[-32600,-32601,-32600,-32600])

    def test_malformed_and_oversize_frames(self):
        result=self.send([b"{}",b'{bad}', b'{"a":0,"a":1}', b"\xff", b"x"*(bridge.MAX_LINE+2000),
                          [], *handshake(), request(2,"ping")])
        self.assertEqual([r["error"]["code"] for r in result[:6]],[-32600,-32700,-32700,-32700,-32600,-32600])
        self.assertEqual(result[-1]["result"],{})

    def test_errors_do_not_echo(self):
        secret="SENSITIVE_TOKEN"
        replies=self.send(handshake()+[tool(2,"not_a_tool"),tool(3,"summary",path=secret),
                                        tool(4,"tasks",expectedSha256=secret),
                                        request(5,"tools/call",name="dwg_window_tasks",arguments=[])])
        self.assertEqual(replies[1]["error"]["code"],-32602)
        self.assertEqual(replies[-1]["error"]["code"],-32602)
        self.assertTrue(all(r["result"]["isError"] for r in replies[2:4]))
        self.assertNotIn(secret,bridge.compact(replies))

    def test_rate_limit(self):
        with patch.object(bridge.time,"monotonic",return_value=2):
            replies=self.send(handshake()+[tool(i,"summary") for i in range(2,33)])
        self.assertFalse(replies[-2]["result"]["isError"])
        self.assertTrue(replies[-1]["result"]["isError"])

    def test_snapshot_isolation_when_selected_file_changes(self):
        with tempfile.TemporaryDirectory() as temp:
            selected = Path(temp) / "export.json"
            selected.write_bytes(DEMO.read_bytes())
            self.snap = bridge.Snapshot(str(selected))
            original = self.snap.digest
            selected.write_text(bridge.compact(candidate()), encoding="utf-8")
            replacement = bridge.Snapshot(str(selected))
            self.assertNotEqual(original, replacement.digest)
            with self.assertRaises(bridge.Invalid):
                bridge.Snapshot(str(selected), original)
            calls = handshake() + [tool(2, "summary", expectedSha256=original),
                                   tool(3, "tasks", expectedSha256=replacement.digest)]
            result = self.send(calls)
            self.assertEqual(result[1]["result"]["structuredContent"]["Total"], 3)
            self.assertTrue(result[2]["result"]["isError"])
            self.snap = replacement
            result = self.send(calls)
            self.assertTrue(result[1]["result"]["isError"])
            self.assertEqual(result[2]["result"]["structuredContent"]["Tasks"][0]["Status"], "exact")
            self.assertEqual(selected.read_bytes(), bridge.compact(candidate()).encode("utf-8"))


def verify_report(path):
    """Cross-check CLI and stdio against one explicitly selected local export."""
    def run(*args, stdin=b""):
        result = process(*args, path=path, stdin=stdin)
        if result.returncode or result.stderr:
            raise SystemExit("The bridge did not accept the report or a query.")
        return result.stdout

    summary = json.loads(run("summary"))
    pin = summary["Baseline"]["ReportSha256"]
    checks = [("summary", {}, summary)]

    def compare(action, **params):
        args = [value for k, v in params.items() for value in ("--" + k, str(v))]
        reply = json.loads(run("--expect-sha", pin, action, *args))
        for key in ("Mode", "Code", "ProjectId", "LinkHead", "ReportSha256"):
            if reply["Baseline"][key] != summary["Baseline"][key]:
                raise SystemExit("Snapshot changed between operations.")
        checks.append((action, params, reply))
        return reply

    first = compare("list", limit=1)
    conflicts = compare("list", status="conflict")
    tasks = compare("tasks", status="pending")
    if (first["Total"] != summary["Total"] or conflicts["Total"] != summary["Counts"].get("conflict", 0)
            or tasks["Total"] != summary["Pending"]):
        raise SystemExit("Filtered count mismatch.")
    if first["Rows"]:
        row = first["Rows"][0]
        item = row["Plan"] if row["Plan"]["Handle"] else row["Front"]
        located = compare("locate", sheet=item["Sheet"], handle=item["Handle"])
        if not located["Rows"] or located["Rows"][0] != row:
            raise SystemExit("Drawing handle lookup mismatch.")
    calls = [tool(i, action, expectedSha256=pin, **params)
             for i, (action, params, _) in enumerate(checks, 2)]
    pipe = run("--expect-sha", pin, "mcp", stdin=rpc_input(handshake() + calls))
    replies = [json.loads(line) for line in pipe.splitlines()]
    if len(replies) != len(calls) + 1 or replies[0]["result"]["protocolVersion"] != bridge.PROTOCOL:
        raise SystemExit("Handshake or message count mismatch.")
    for msg, call, (_, _, expected) in zip(replies[1:], calls, checks):
        got = msg["result"]
        if (msg["id"] != call["id"] or got["isError"] or got["structuredContent"] != expected
                or json.loads(got["content"][0]["text"]) != expected):
            raise SystemExit("CLI and stdio evidence differ.")
    print(bridge.compact(dict(Verified=True, Calls=len(calls), Mode=summary["Baseline"]["Mode"],
                              Total=summary["Total"], Pending=summary["Pending"], Counts=summary["Counts"],
                              WarningCount=summary["WarningCount"])))


if __name__ == "__main__":
    if sys.argv[1:2] == ["--report"]:
        if len(sys.argv) != 3:
            raise SystemExit("Specify exactly one report.")
        verify_report(sys.argv[2])
    else:
        unittest.main(verbosity=2)
