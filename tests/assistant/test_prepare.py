"""Local integration tests. No client account, model, or DWG required."""
from concurrent.futures import ThreadPoolExecutor
from hashlib import sha256
import json
import os
from pathlib import Path
import runpy
import subprocess
import sys
import tempfile
import unittest
from unittest import mock


ROOT = Path(__file__).resolve().parents[2]
GEN = ROOT / "tools/assistant/prepare.py"
API = runpy.run_path(str(GEN))
CORE = API["core"]
fixture = runpy.run_path(str(ROOT / "tests/comments/test_selected.py"))
COMMAND = [sys.executable, "-I", "-B", "-X", "utf8", str(GEN)]


class Setup(unittest.TestCase):
    def setUp(self):
        tmp = tempfile.TemporaryDirectory(prefix="DWG & ' ")
        self.addCleanup(tmp.cleanup)
        self.root = Path(tmp.name).resolve()
        self.parent = self.root / "中文 方案"
        self.parent.mkdir()
        self.view = self.root / "full-private.json"
        self.comments = self.root / "comments-from-browser.json"
        view, comments = fixture["sources"]()
        self.view.write_bytes(view)
        self.comments.write_bytes(comments)

    def generate(self, name="both"):
        return API["prepare"](self.view, self.comments, self.parent, name)

    def verify(self, rec):
        return API["verify"](rec["workspace"], rec["sha256"], rec["client"])

    def test_portable_workspace_without_tools_and_optional_stdio(self):
        for client in ("generic", "local-llm_2", "a", "a" * 32):
            with self.subTest(client=client), mock.patch.object(subprocess, "Popen", side_effect=AssertionError):
                rec = (API["prepare"](self.view, self.comments, self.parent)
                       if client == "generic" else self.generate(client))
                self.assertEqual(self.verify(rec), rec)
                self.assertEqual(rec["client"], client)
                w = Path(rec["workspace"])
                self.assertEqual({path.name for path in w.iterdir()}, {
                    "selection.json", "handoff.json", "mcp-stdio.json", "README.md",
                    f"edits-{client}.template.json", f"reply-{client}.template.json"})
                portable = json.loads((w / "handoff.json").read_bytes())
                self.assertEqual(set(portable), {"format", "client", "selection", "templates", "rules", "instructions"})
                self.assertEqual(portable["format"], "plotnib/handoff/1")
                self.assertEqual(portable["client"], client)
                self.assertEqual(portable["selection"], json.loads((w / "selection.json").read_bytes()))
                self.assertEqual(set(portable["rules"]), {"reply", "edits"})
                self.assertEqual(set(portable["templates"]), set(portable["rules"]))
                self.assertEqual(portable, API["handoff"](CORE.Snapshot(self.view.read_bytes(),
                                                                        self.comments.read_bytes()), client))
                for key in (w.name, self.comments.name, self.view.name, "UNPICKED_LABEL",
                            "SECRET_FOLDER", "DO_NOT_COPY", "NESTED_TEXT", "dwg_set_detail", "mcp-stdio",
                            "python.exe", "selected.py", "mcp_config.json"):
                    self.assertNotIn(key, CORE.compact(portable))
                for kind in ("edits", "reply"):
                    self.assertEqual(portable["templates"][kind],
                                     json.loads((w / f"{kind}-{client}.template.json").read_bytes()))
                    self.assertEqual(portable["templates"][kind]["client"], client)
                config = json.loads((w / "mcp-stdio.json").read_bytes())
                self.assertEqual(config, {"command": str(API["PYTHON"]), "args": [
                    "-I", "-B", "-X", "utf8", str(API["READER"]), "--client", client, "--packet",
                    str(w / "selection.json"), "--expect", rec["sha256"], "serve"]})
            # Exercise the generated public stdio arguments independently of --verify.
            if client == "local-llm_2":
                wire = [
                    dict(id=1, method="initialize", params=dict(protocolVersion=CORE.PROTOCOL, capabilities={},
                                                                clientInfo=dict(name="test", version="1"))),
                    dict(method="notifications/initialized", params={}),
                    dict(id=2, method="tools/list", params={}),
                    *(dict(id=i, method="tools/call", params=dict(name="dwg_set_summary", arguments=arguments))
                      for i, arguments in enumerate([dict(template="reply"), dict(template="edits"),
                                                     dict(template="reply", client="codex")], 3))]
                raw = b"".join(CORE.compact(dict(jsonrpc="2.0", **m)).encode() + b"\n" for m in wire)
                out = subprocess.check_output([config["command"], *config["args"]], input=raw, cwd=self.root, timeout=20)
                msgs = [json.loads(line) for line in out.splitlines()]
                self.assertEqual([t["name"] for t in msgs[1]["result"]["tools"]], API["TOOLS"])
                for msg, kind in zip(msgs[2:4], ("reply", "edits")):
                    body = json.loads(msg["result"]["content"][0]["text"])
                    self.assertEqual(body["template"], portable["templates"][kind])
                self.assertEqual(msgs[-1]["error"]["code"], -32602)

    def test_portable_identity_and_no_launch_on_verify(self):
        rec = self.generate("agy-2")
        w = Path(rec["workspace"])
        answer = json.loads((w / "reply-agy-2.template.json").read_bytes())
        answer["replies"] = [dict(number=1, kind="待核", text="需确认尺寸")]
        p = w / "reply-agy-2-3.json"
        with mock.patch.object(subprocess, "Popen", side_effect=AssertionError):
            p.write_bytes(b"\xef\xbb\xbf" + CORE.compact(answer).encode())
            self.assertEqual(self.verify(rec), rec)
            for forged in ("agy", "agy-2-3", "codex", "generic", ["agy-2"]):
                p.write_bytes(CORE.compact(dict(answer, client=forged)).encode())
                with self.assertRaises(CORE.Invalid):
                    self.verify(rec)
            p.unlink()
            for name in ("handoff.json", "mcp-stdio.json", "reply-agy-2.template.json", "edits-agy-2.template.json",
                         "reply-agy.json", "reply-agy-2-.json", "reply-agy-2-" + "x" * 31 + ".json", ".agents"):
                path = w / name
                save = path.read_bytes() if path.exists() else None
                path.write_bytes(CORE.compact(answer).encode())
                with self.subTest(name=name), self.assertRaises(CORE.Invalid):
                    self.verify(rec)
                if save is not None:
                    path.write_bytes(save)
                else:
                    path.unlink()
            self.assertEqual(self.verify(rec), rec)

    def test_invalid_client_never_creates_a_workspace(self):
        for client in ("", 1, None, True, {}, [], "Agy", "a\n", "a\x00", "a\r", "0x", "a/b", "..", "a\\b",
                       "x.y", "foo:bar", "a" * 33, "__proto__", "constructor", "prototype", "中文", " a", "a "):
            with self.subTest(client=client), self.assertRaises(CORE.Invalid):
                self.generate(client)
        with self.assertRaises(CORE.Invalid):
            API["main"](["--snapshot", str(self.view), "--comments", str(self.comments), "--parent", str(self.parent),
                         "--client", "agy", "--client", "codex"])
        self.assertFalse(list(self.parent.iterdir()))

    def test_legacy_verification_without_subprocess(self):
        for client in ("both", "agy", "codex"):
            rec = self.generate(client)
            with mock.patch.object(subprocess, "Popen", side_effect=AssertionError):
                args = ["--verify", rec["workspace"], "--expect", rec["sha256"]]
                self.assertEqual(API["main"](args + ["--client", client]), rec)
                if client == "both":
                    self.assertEqual(API["main"](args), rec)
                    with self.assertRaises(CORE.Invalid):
                        API["main"](args + ["--client", "generic"])

    def test_all_clients_concurrent_and_offline(self):
        clients = ["both", "agy", "codex"]
        with ThreadPoolExecutor(max_workers=3) as pool:
            records = list(pool.map(self.generate, clients))
        self.assertEqual(len({r["sha256"] for r in records}), 1)
        self.assertEqual(len({r["workspace"] for r in records}), 3)
        self.view.unlink()
        self.comments.unlink()
        for rec in records:
            w, client = Path(rec["workspace"]), rec["client"]
            self.assertEqual(w.parent, self.parent)
            self.assertEqual(rec, self.verify(rec))
            self.assertEqual(rec["notes"], 15)
            self.assertEqual(rec["objects"], 131)
            self.assertEqual(sha256((w / "selection.json").read_bytes()).hexdigest(), rec["sha256"])
            for p in w.rglob("*"):
                if p.is_file():
                    self.assertNotEqual(p.suffix.lower(), ".dwg")
                    for word in (self.view.name, self.comments.name, "UNPICKED_LABEL",
                                 "SECRET_FOLDER", "DO_NOT_COPY", "NESTED_TEXT"):
                        self.assertNotIn(word.encode(), p.read_bytes())
            for kind, name in [("agy", ".agents/mcp_config.json"), ("codex", ".codex/config.toml")]:
                use = client in ("both", kind)
                self.assertEqual((w / name).exists(), use)
                t = w / f"reply-{kind}.template.json"
                self.assertEqual(t.exists(), use)
                if use:
                    info = json.loads(t.read_bytes())
                    self.assertEqual(info["client"], kind)
                    self.assertEqual(info["replies"], [])
                    selected = API["selection"]["Selected"]((w / "selection.json").read_bytes(), rec["sha256"], kind)
                    for template in ("edits", "reply"):
                        saved = json.loads((w / f"{template}-{kind}.template.json").read_bytes())
                        self.assertEqual(selected.query("summary", {"template": template})["template"], saved)
            self.assertTrue((w / ".agents/skills/plotnib/SKILL.md").is_file())
            if client != "codex":
                config = json.loads((w / ".agents/mcp_config.json").read_bytes())
                self.assertEqual(list(config["mcpServers"]), ["plotnib"])
                service = config["mcpServers"]["plotnib"]
                self.assertEqual(service["enabledTools"], API["TOOLS"])
                self.assertEqual(service["cwd"], str(w))
                self.assertEqual(service["args"][-2], rec["sha256"])
                self.assertEqual(service["args"][service["args"].index("--client")+1], "agy")
            if client != "agy" and sys.version_info >= (3, 11):
                import tomllib
                servers = tomllib.loads((w / ".codex/config.toml").read_text("utf8"))["mcp_servers"]
                self.assertEqual(list(servers), ["plotnib"])
                self.assertEqual(servers["plotnib"]["enabled_tools"], API["TOOLS"])
                self.assertEqual(servers["plotnib"]["args"][-2], rec["sha256"])
                args = servers["plotnib"]["args"]
                self.assertEqual(args[args.index("--client")+1], "codex")

    def test_bound_replies(self):
        rec = self.generate()
        w = Path(rec["workspace"])
        packet = json.loads((w / "reply-agy.template.json").read_bytes())
        packet["replies"] = [dict(number=1, kind="建议", text="仅复核两张图的窗")]
        path = w / "reply-agy-2.json"
        path.write_bytes(CORE.compact(packet).encode())
        self.assertEqual(self.verify(rec), rec)
        for key, value in [("replies", packet["replies"] * 2), ("client", "codex"),
                           ("snapshot", rec["sha256"]), ("commentsSha256", rec["sha256"]),
                           ("replies", [dict(number=16, kind="待核", text="x")]),
                           ("format", "anything"), ("command", "ignored")]:
            path.write_bytes(CORE.compact({**packet, key: value}).encode())
            with self.assertRaises(CORE.Invalid):
                self.verify(rec)

    def test_modified_profiles_packet_and_other_files(self):
        rec = self.generate()
        root = Path(rec["workspace"])
        for name in ("selection.json", ".codex/config.toml", ".agents/mcp_config.json",
                     "reply-agy.template.json", ".agents/skills/plotnib/SKILL.md", "README.md",
                     "AGENTS.md", ".git", ".env", ".agents/plugin.json", ".codex/extra", "hidden.dwg"):
            path = root / name
            save = path.read_bytes() if path.exists() else None
            path.write_bytes(b"wrong")
            with self.subTest(name=name), self.assertRaises(CORE.Invalid):
                self.verify(rec)
            if save is not None:
                path.write_bytes(save)
            else:
                path.unlink()
        with self.assertRaises(CORE.Invalid):
            self.verify({**rec, "client": "agy"})
        with self.assertRaises(CORE.Invalid):
            self.verify({**rec, "sha256": "0"*64})
        self.assertEqual(self.verify(rec), rec)

    def test_parent_settings_are_not_loaded_or_modified(self):
        marker = self.root / "AGENTS.md"
        marker.write_text("untrusted", encoding="utf8")
        self.assertTrue(self.generate("agy")["parentSettings"])
        self.assertEqual(marker.read_bytes(), b"untrusted")

    def test_mismatched_notes_create_nothing(self):
        self.view.write_bytes(self.view.read_bytes() + b"\n")
        with self.assertRaises(CORE.Invalid):
            self.generate()
        self.assertFalse(list(self.parent.iterdir()))

    def test_shared_file_aliases(self):
        rec = self.generate()
        w = Path(rec["workspace"])
        for original in (self.view, self.comments, w/"selection.json", w/".codex/config.toml",
                         w/".agents/mcp_config.json", w/"reply-codex.template.json"):
            alias = self.root / "alias.json"
            try:
                os.link(original, alias)
            except (OSError, NotImplementedError):
                self.skipTest("Volume does not support test hard links")
            try:
                with self.subTest(name=original.name), self.assertRaises(CORE.Invalid):
                    if original in (self.view, self.comments):
                        self.generate()
                    else:
                        self.verify(rec)
            finally:
                alias.unlink()

    def test_bad_directories(self):
        for name in (".plotnib", "x$y", "%USERPROFILE%"):
            parent = self.parent / name
            parent.mkdir()
            with self.assertRaises(CORE.Invalid):
                API["prepare"](self.view, self.comments, parent)
            self.assertFalse(list(parent.iterdir()))

    def test_invalid_pair_cli(self):
        command = COMMAND + ["--snapshot", str(self.view), "--comments", str(self.view),
                             "--parent", str(self.parent), "--client", "codex"]
        proc = subprocess.run(command, capture_output=True, timeout=20)
        self.assertEqual(proc.returncode, 2)
        self.assertTrue(json.loads(proc.stderr)["error"])
        self.assertFalse(proc.stdout)
        self.assertFalse(list(self.parent.iterdir()))

    def test_cli_with_local_runtime(self):
        args = ["--snapshot", str(self.view), "--comments", str(self.comments), "--parent", str(self.parent)]
        first = subprocess.run(COMMAND + args, capture_output=True, timeout=40, check=True)
        rec = json.loads(first.stdout)
        self.assertEqual(rec["client"], "generic")
        self.assertTrue((Path(rec["workspace"]) / "handoff.json").is_file())
        again = subprocess.run(COMMAND + ["--verify", rec["workspace"], "--expect", rec["sha256"]],
                               capture_output=True, timeout=25, check=True)
        self.assertEqual(again.stdout, first.stdout)


if __name__ == "__main__":
    unittest.main()
