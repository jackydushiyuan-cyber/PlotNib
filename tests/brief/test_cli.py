"""Unit, CLI, JS, and optional Windows C# checks for the office drafting entry point."""
from __future__ import annotations

import base64
from copy import deepcopy
import hashlib
import importlib.util
import itertools
import json
import os
from pathlib import Path
import shutil
import subprocess
import sys
import tempfile
import unittest

sys.dont_write_bytecode = True
HERE = Path(__file__).resolve().parent
ROOT = HERE.parents[1]
TOOL = ROOT / "tools" / "office-brief" / "brief.py"
PROJECT = ROOT / "tests" / "design" / "project.json"
MANUAL = HERE / "office-manual.json"
SPEC = importlib.util.spec_from_file_location("brief_cli", TOOL)
cli = importlib.util.module_from_spec(SPEC)
SPEC.loader.exec_module(cli)
compact = cli.bridge.compact
SHA = hashlib.sha256(PROJECT.read_bytes()).hexdigest()
SOURCE = ["--project", str(PROJECT)]
SELECT = SOURCE + ["--entry", "test_course", "--entry", "test_engineering", "--expect-sha256", SHA]
BASE = ["make", "--width", "2100", "--height", "3360", "--setback", "900"]


def args(*items):
    return cli.dispatch([str(x) for x in items])


def process(argv, code=0, data=None, folder=ROOT):
    result = subprocess.run([sys.executable, "-I", "-B", "-X", "utf8", str(TOOL), *argv],
                            input=data, stdout=subprocess.PIPE, stderr=subprocess.PIPE, cwd=folder, timeout=20)
    if result.returncode != code or result.stderr or result.stdout.count(b"\n") != 1:
        raise AssertionError((result.returncode, result.stderr[:256], result.stdout[:256]))
    return json.loads(result.stdout.decode("ascii"))


def create_brief(project=PROJECT, entries=("test_course", "test_engineering"), width=1500):
    return cli.make(width, 3360, 900, str(project), list(entries), None)


def json_bytes(obj):
    return compact(obj).encode("ascii")


def cases():
    for w, h, s in itertools.product(range(1500, 2101, 100), (3360, 3600, 3840), range(900, 1801, 100)):
        expected = dict(format="plotnib/office-brief/1", windowWidth=w, floorHeight=h, lobbySetback=s,
                        sourceSha256=None, entries=[])
        yield json_bytes(expected), expected
    for ids in ([], ["x_1", "A", "a"], ["X"*80], ["item"+str(i) for i in range(32)]):
        expected = dict(json.loads(MANUAL.read_bytes()), entries=ids, sourceSha256=SHA)
        yield json_bytes(expected), expected
    linked = create_brief()
    yield json_bytes(linked), linked
    raw = MANUAL.read_bytes().strip()
    obj = json.loads(raw)
    for value in [b"\xef\xbb\xbf"+raw, b" "*(32768-len(raw))+raw,
                  raw.replace(b"format", b"fo\\u0072mat"), raw.replace(b"/", b"\\/")]:
        yield value, obj
    for key in obj:
        copy = dict(obj)
        del copy[key]
        yield json_bytes(copy), None
        yield b"{"+json_bytes(key)+b":"+json_bytes(obj[key])+b","+raw[1:], None
    for value in [b"", b"null", b"[]", b"{} ", b"{}", raw+b"x", raw+b"{}", raw[:-1]+b",}",
                  b" "*(32769-len(raw))+raw, b"\xef\xbb\xbf"*2+raw, b"\x00"+raw,
                  raw.replace(b"sourceSha256", b"SourceSha256"),
                  b'{"path":"secret",'+raw[1:], b'{"__proto__":{},'+raw[1:],
                  b'{"\\u0065ntries":[], '+raw[1:], b'{"format":false,'+raw[1:]]:
        yield value, None
    for old, new in [(b"2100", b"2100.0"), (b"2100", b"2.1e3"), (b"3360", b"3360.0000000000001"),
                     (b"900", b"9e2"), (b"900", b"+900"), (b"900", b"0900"), (b"900", b"NaN")]:
        yield raw.replace(old, new), None
    for key, vals in {
        "format": ["other", None], "windowWidth": [2101, 1499, 2099, 1850, True, "2100", None, [], {}],
        "floorHeight": [3359, 3361, 3601, 3841, "3360", 3359.99], "lobbySetback": [901, 899, "900", 1801],
        "sourceSha256": ["A"*64, "a"*65, "a"*63, SHA+"\n", {}, [], True],
        "entries": [["not_pinned"], None, ["../x"], {}, "x"],
    }.items():
        for val in vals:
            yield json_bytes(dict(obj, **{key: val})), None
    for value in [["x", "x"], ["a"*81], ["1x"], ["?x"], ["cn.1"], ["../../filename"], ["x\n"],
                  ["中文"], ["constructor"], ["toString"], ["prototype"], ["hasOwnProperty"],
                  ["x;EXEC"], [None], [{}], [False], [5], ["item"+str(i) for i in range(33)]]:
        yield json_bytes(dict(obj, sourceSha256=SHA, entries=value)), None


class OfficeCli(unittest.TestCase):
    def setUp(self):
        scratch = tempfile.TemporaryDirectory(prefix="brief-demo-")
        self.addCleanup(scratch.cleanup)
        self.temp = Path(scratch.name)
        self.fixture = json.loads(PROJECT.read_bytes())

    def save(self, doc, name="spec.json"):
        out = self.temp / name
        out.write_bytes(doc if isinstance(doc, bytes) else json_bytes(doc))
        return str(out)

    def test_domains_and_exact_grammar(self):
        self.assertEqual(args("choices")["combinations"], 210)
        self.assertEqual(args("choices")["domain"]["floorHeight"], [3360, 3600, 3840])
        for i, (raw, expected) in enumerate(cases()):
            if expected is None:
                with self.assertRaises(cli.Invalid, msg=str(i)):
                    cli.parse_brief(raw)
            else:
                self.assertEqual(cli.parse_brief(raw), expected)
                if i < 210:
                    actual = cli.make(expected["windowWidth"], expected["floorHeight"],
                                      expected["lobbySetback"], None, [], None)
                    self.assertEqual(json_bytes(actual), raw)
        for raw in [b"\xff", MANUAL.read_text("utf8").encode("utf-16"), b"\x80"]:
            with self.assertRaises(cli.Invalid):
                cli.parse_brief(raw)

    def test_no_implicit_selection_or_paths(self):
        for cmd in [
            BASE+SOURCE, BASE+["--entry", "test_course"], BASE+["--expect-sha256", SHA],
            BASE+["--output", "copy.json"], BASE+["--width", "1800"],
            ["choices", *SOURCE, *SOURCE], ["choices", "--offset", "1"], ["choices", "--offset", "-1"],
            ["preview", *SOURCE], ["preview", *SELECT, "--entry", "test_course"],
            ["preview", *SOURCE, "--entry", "../bad"], ["preview", *SOURCE, "--entry", "test_candidate"],
            ["preview", *SOURCE, "--entry", "unknown"], ["preview", *SELECT, "--expect-sha256", SHA],
            ["preview", *SOURCE, "--entry", "test_course", "--expect-sha256", "f"*65],
            ["preview", *SOURCE]+sum((["--entry", "k"+str(i)] for i in range(33)), []),
            ["check", "--brief", str(MANUAL), "--brief", str(MANUAL)],
            ["check", "--brief", "tests/../input.json"], ["check", "--brief", "//network/file.json"],
        ]:
            with self.assertRaises(cli.Invalid, msg=str(cmd[0])):
                args(*cmd)
        for index in (2, 4, 6):
            for wrong in [BASE[index]+".0", "0"+BASE[index], "+"+BASE[index], BASE[index]+"e0", "-1", "０"]:
                cmd = BASE.copy()
                cmd[index] = wrong
                with self.assertRaises(cli.Invalid):
                    args(*cmd)
        other = self.save(MANUAL.read_bytes(), "drawing.dwg")
        with self.assertRaises(cli.Invalid):
            args("check", "--brief", other)

    def test_page_and_privacy(self):
        page = args("choices", *SOURCE)
        self.assertEqual(page["sourceSha256"], SHA)
        self.assertEqual([r["entry"] for r in page["entries"]], ["test_course", "test_engineering"])
        self.assertEqual(page["excludedCount"], 1)
        self.assertEqual(page["entries"][0]["priority"], 5)
        self.assertTrue(page["entries"][1]["mandatory"])
        src = self.fixture["sources"][0]
        src["file"] = {"path": "leak/path.dwg"}
        src["title"] = "UNTRUSTED OPEN A FILE"
        src["entries"] = [dict(src["entries"][0], id="k%03d" % n, text="powershell -do_not_run")
                          for n in range(65)]
        path = self.save(self.fixture)
        first = cli.choices(path, 0)
        nxt = cli.choices(path, first["nextOffset"])
        self.assertEqual(len(first["entries"]), 64)
        self.assertEqual(len(nxt["entries"]), 2)
        self.assertIsNone(nxt["nextOffset"])
        for word in ("powershell", "UNTRUSTED", "leak", "spec.json", "888"):
            self.assertNotIn(word, compact(first))

    def test_draft_cannot_override_unmet_code(self):
        out = args("preview", *SELECT)
        self.assertEqual(out["allowed"], [1500])
        self.assertEqual(out["conflicts"], [{"Higher":"test_course","Lower":"test_engineering"}])
        self.assertEqual(out["accepted"], ["test_course"])
        linked = create_brief()
        self.assertEqual(set(linked), cli.EXPECTED)
        self.assertEqual(linked["sourceSha256"], SHA)
        check = cli.check(linked, str(PROJECT))
        self.assertEqual(check["state"], "pending")
        self.assertEqual(check["engineeringAssessment"], "not_assessed")
        self.assertEqual(check["unmet"], {"course": [], "engineering": ["test_engineering"]})
        self.assertIn("selected_width_outside_draft", args(*BASE, *SELECT)["issues"])
        partial = create_brief(entries=["test_engineering"], width=2100)
        self.assertEqual(cli.check(partial, str(PROJECT))["state"], "draft")
        partial["windowWidth"] = 1500
        self.assertEqual(cli.check(partial, str(PROJECT))["state"], "pending")

    def test_ties_off_grid_and_compatible_intersection(self):
        self.fixture["sources"][1]["level"] = 5
        ids = ["test_course", "test_engineering"]
        path = self.save(self.fixture)
        tied = cli.preview(path, list(reversed(ids)))
        self.assertEqual(tied["conflicts"], [{"Tie": ids}])
        self.assertEqual(tied["allowed"], [])
        self.assertEqual(cli.make(1500, 3360, 900, path, ids, None)["state"], "pending")
        rule = self.fixture["sources"][0]["entries"][0]["rule"]
        rule["value"] = 1750
        self.assertIn("no_available_width", cli.preview(self.save(self.fixture), ids)["issues"])
        rule.update(op="max", value=1850)
        self.assertEqual(cli.preview(self.save(self.fixture), ids)["allowed"], [1600, 1700, 1800])

    def test_current_source_required(self):
        linked = create_brief()
        changed = self.save(PROJECT.read_bytes()+b"\n", "changed.json")
        self.assertEqual(cli.check(linked, None)["issues"], ["project_required"])
        self.assertEqual(cli.check(linked, changed)["issues"], ["source_changed"])
        self.assertEqual(cli.check(linked, str(self.temp/"missing.json"))["state"], "pending")
        self.assertEqual(cli.check(linked, self.save(b"{}"))["state"], "pending")
        invalid = dict(linked, sourceSha256=hashlib.sha256(b"{}").hexdigest())
        self.assertEqual(cli.check(invalid, self.save(b"{}"))["issues"], ["project_unavailable_or_invalid"])
        self.assertEqual(cli.check(dict(linked, entries=[]), str(PROJECT))["state"], "pending")
        self.assertEqual(cli.check(dict(linked, entries=["test_candidate"]), str(PROJECT))["allowed"], [])
        self.assertEqual(cli.check(dict(linked, entries=["unknown"]), str(PROJECT))["allowed"], [])
        manual = args(*BASE)
        self.assertEqual(cli.check(manual, None)["state"], "manual")
        self.assertEqual(cli.check(manual, str(PROJECT))["state"], "pending")
        self.assertEqual(cli.make(1500, 3360, 900, changed, linked["entries"], SHA)["issues"], ["source_changed"])
        for edit in [dict(enabled=False), dict(status="pending"), dict(kind="其他")]:
            project = deepcopy(self.fixture)
            project["sources"][0].update(edit)
            path = self.save(project)
            wrong = dict(linked, sourceSha256=hashlib.sha256(Path(path).read_bytes()).hexdigest())
            result = cli.check(wrong, path)
            self.assertEqual(result["state"], "pending")
            self.assertNotIn("unmet", result)
            with self.assertRaises(cli.Invalid):
                cli.preview(path, ["test_course"])


    def test_stdout_only_and_stdin(self):
        for argv, code in [
            (["--help"], 0), (["make", "--help"], 0), (["preview", *SELECT], 0),
            (BASE + SELECT, 5), (["choices", "--project", "secret-project-name.json"], 2),
            (["--bad", "secret-project-name.json"], 2), (["check", "--brief", str(MANUAL)], 0),
        ]:
            out = process(argv, code, folder=self.temp)
            self.assertNotIn("secret-project-name", compact(out))
        generated = process(BASE, folder=self.temp)
        self.assertEqual(generated, json.loads(MANUAL.read_bytes()))
        cmd = ["check", "--brief", "-"]
        self.assertEqual(process(cmd, 0, json_bytes(generated)+b"\r\n", self.temp)["state"], "manual")
        record = json_bytes(create_brief())
        self.assertEqual(process(cmd, 5, record, self.temp)["issues"], ["project_required"])
        self.assertEqual(process(cmd+SOURCE, 5, record, self.temp)["unmet"]["engineering"], ["test_engineering"])
        self.assertEqual(process(cmd, 2, b" "*32769, self.temp)["state"], "invalid")
        self.assertFalse(list(self.temp.iterdir()))

    @unittest.skipUnless(os.name == "nt", "Windows PowerShell unavailable")
    def test_powershell_51_pipe_and_ascii_file(self):
        shell = Path(os.environ["WINDIR"]) / "System32/WindowsPowerShell/v1.0/powershell.exe"
        if not shell.is_file():
            self.skipTest("Windows PowerShell unavailable")
        env = dict(os.environ, OFFICE_PY=sys.executable, OFFICE_TOOL=str(TOOL), OFFICE_SPEC=str(PROJECT))
        script = r"""
$ErrorActionPreference = 'Stop'
if ($PSVersionTable.PSVersion.Major -ne 5 -or $PSVersionTable.PSVersion.Minor -ne 1) {throw 'Expected 5.1'}
$tool = $env:OFFICE_TOOL
$project = $env:OFFICE_SPEC
$py = $env:OFFICE_PY
$view = & $py -I -B -X utf8 $tool choices --project $project
if ($LASTEXITCODE -ne 0) {throw $view}
$sha = ($view | ConvertFrom-Json).sourceSha256
$draft = & $py -I -B -X utf8 $tool make --project $project --entry test_engineering --expect-sha256 $sha --width 2100 --height 3360 --setback 900
if ($LASTEXITCODE -ne 0) {throw $draft}
$draft | Out-File -LiteralPath '.\draft.json' -NoClobber -Encoding ascii -Width 32768
$draft | & $py -I -B -X utf8 $tool check --brief - --project $project
if ($LASTEXITCODE -ne 0) {throw 'Pipe check failed'}
& $py -I -B -X utf8 $tool check --brief '.\draft.json' --project $project
if ($LASTEXITCODE -ne 0) {throw 'File check failed'}
"""
        run = subprocess.run([str(shell), "-NoProfile", "-NonInteractive", "-Command", script],
                             env=env, cwd=self.temp, stdout=subprocess.PIPE, stderr=subprocess.PIPE, timeout=30)
        self.assertEqual(run.returncode, 0, run.stderr[:400])
        results = [json.loads(line) for line in run.stdout.splitlines()]
        self.assertEqual(len(results), 2)
        self.assertEqual(results[0], results[1])
        self.assertEqual(results[0]["state"], "draft")
        self.assertEqual([results[0][k] for k in cli.DOMAIN], [2100, 3360, 900])
        data = (self.temp / "draft.json").read_bytes()
        self.assertEqual(data.strip(), json_bytes(create_brief(entries=["test_engineering"], width=2100)))
        self.assertEqual(cli.parse_brief(data)["floorHeight"], 3360)

    @unittest.skipUnless(shutil.which("node"), "Node.js unavailable")
    def test_js_reader_and_recommendations(self):
        inputs = list(cases())
        examples = []
        for priority in range(1, 6):
            for rank in range(1, 6):
                for op, value in (("eq", 1500), ("min", 1800), ("max", 1890), ("eq", 1650)):
                    obj = deepcopy(self.fixture)
                    term = obj["sources"][0]["entries"][0]
                    term["level"] = priority
                    term["rule"].update(op=op, value=value)
                    obj["sources"][1]["level"] = rank
                    examples.append(obj)
        script = r"""
const fs=require('node:fs'),vm=require('node:vm'),crypto=require('node:crypto');
const payload=JSON.parse(fs.readFileSync(0,'ascii'));
const source=['web/criteria.js','web/office-data.js'].map(f=>fs.readFileSync(f,'utf8')).join('\n');
const tools=vm.runInNewContext(source+'\n;({winSpec,officeRecommend,officeBriefRead})',
  {crypto:crypto.webcrypto,TextDecoder},{contextCodeGeneration:{strings:false,wasm:false}});
(async()=>{
  const read=payload.raw.map(s=>{try{return tools.officeBriefRead(s)}catch{return null}});
  const suggestions=[];
  for(const raw of payload.projects){
    const project=await tools.winSpec(Buffer.from(raw));
    const {allowed,conflicts}=tools.officeRecommend(project,['test_engineering','test_course']);
    suggestions.push({allowed,conflicts});
  }
  process.stdout.write(JSON.stringify({read,suggestions}));
})().catch(e=>{console.error(e);process.exitCode=1});
"""
        payload = dict(raw=[v.decode("utf8") for v, _ in inputs], projects=[compact(o) for o in examples])
        output = subprocess.run([shutil.which("node"), "-e", script], cwd=ROOT, input=json_bytes(payload),
                                stdout=subprocess.PIPE, check=True, timeout=30)
        result = json.loads(output.stdout)
        self.assertEqual(result["read"], [expected for _, expected in inputs])
        self.assertEqual(len(result["suggestions"]), len(examples))
        for obj, expected in zip(examples, result["suggestions"]):
            data = cli.preview(self.save(obj), ["test_engineering", "test_course"])
            self.assertEqual({k: data[k] for k in ("allowed", "conflicts")}, expected)

    @unittest.skipUnless(os.name == "nt", "Windows .NET Framework probe unavailable")
    def test_csharp_reader_and_canonical_bytes(self):
        csc = Path(os.environ["WINDIR"]) / "Microsoft.NET/Framework64/v4.0.30319/csc.exe"
        if not csc.is_file():
            self.skipTest("Windows .NET Framework compiler unavailable")
        exe = self.temp / "BriefProbe.exe"
        subprocess.run([str(csc), "/nologo", "/codepage:65001", "/utf8output", "/optimize+", "/platform:x64",
                        "/langversion:5", "/warnaserror", "/target:exe", "/out:"+str(exe),
                        str(ROOT / "src/OfficeBrief.cs"), str(HERE / "BriefProbe.cs")],
                       cwd=self.temp, check=True, timeout=30)
        inputs = list(cases())
        data = b"".join(base64.b64encode(v)+b"\n" for v, _ in inputs)
        result = subprocess.run([str(exe)], cwd=self.temp, input=data, check=True,
                                stdout=subprocess.PIPE, timeout=30).stdout.splitlines()
        self.assertEqual(len(result), len(inputs))
        for i, (line, (_, expected)) in enumerate(zip(result, inputs)):
            actual = None if line == b"INVALID" else base64.b64decode(line)
            self.assertEqual(actual, None if expected is None else json_bytes(expected), str(i))


if __name__ == "__main__":
    unittest.main(verbosity=2)
