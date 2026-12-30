"""Offline Codex discovery smoke test for a trusted, freshly generated SYNTHETIC workspace.

Use Python 3.11+ from the same executable used by the workspace generator.
Pass absolute local paths for --workspace, --out-parent and --codex (trusted
Codex executable or npm codex.cmd). Use a dedicated test parent outside the
workspace. Never use real project data, an untrusted checkout or arbitrary configs.
Discover and call tools in an ephemeral thread. No login, model turn or trust changes.
The temporary profile separates local state. It is not an OS or network sandbox.
"""
import argparse
import hashlib
import json
import os
from pathlib import Path
import queue
import runpy
import shutil
import subprocess
import sys
import tempfile
import threading
import time
import tomllib

ROOT = Path(__file__).resolve().parents[2]
TOOLS = ["dwg_set_summary", "dwg_set_detail"]
SKILL = Path(".agents/skills/plotnib/SKILL.md")


def require(ok, message):
    if not ok:
        raise ValueError(message)


def local(value):
    path = Path(value)
    require(path.is_absolute() and not path.drive.startswith("\\\\"), "Expected an absolute local path")
    return path.resolve(strict=True)


def checked(workspace):
    reader = ROOT / "tools/set-comments/selected.py"
    packet = workspace / "selection.json"
    cfg = workspace / ".codex/config.toml"
    skill = workspace / SKILL
    for path in (reader, packet, cfg, skill):
        require(path.resolve(strict=True) == path and path.is_file(), "Unexpected redirected fixture path")
    require(cfg.stat().st_size <= 65536 and 0 < packet.stat().st_size <= 4 * 1024 * 1024, "Invalid test size")
    raw = cfg.read_bytes()
    digest = hashlib.sha256(packet.read_bytes()).hexdigest()
    expected = dict(command=str(Path(sys.executable).resolve()), cwd=str(workspace), enabled_tools=TOOLS,
                    args=["-I", "-B", "-X", "utf8", str(reader), "--client", "codex",
                          "--packet", str(packet), "--expect", digest, "serve"])
    require(tomllib.loads(raw.decode("utf8")) == {"mcp_servers": {"plotnib": expected}},
            "Unexpected config, interpreter, reader, packet digest or tools")
    source = (ROOT / "skills/plotnib/SKILL.md").read_bytes()
    require(skill.read_bytes() == source, "Expected the shipped plotnib skill")
    expected_view = runpy.run_path(str(reader))['Selected'](packet.read_bytes(), digest, "codex")
    return raw, source, expected_view


def launch(cli, root, cwd):
    profile = root / "profile"
    profile.mkdir()
    env = {k: os.environ[k] for k in ("SystemRoot", "WINDIR", "SystemDrive", "PATHEXT",
                                      "PROCESSOR_ARCHITECTURE", "ComSpec") if k in os.environ}
    env.update({k: str(profile) for k in ("HOME", "USERPROFILE", "LOCALAPPDATA", "APPDATA", "XDG_CONFIG_HOME",
                                          "XDG_CACHE_HOME", "TEMP", "TMP", "TMPDIR")})
    env.update(CODEX_HOME=str(root / "codex"), NO_COLOR="1", OPENAI_BASE_URL="http://127.0.0.1:9/v1")
    env.update({k: "http://127.0.0.1:9" for k in ("HTTP_PROXY", "HTTPS_PROXY", "ALL_PROXY")})
    dirs = [Path(sys.executable).parent, cli.parent]
    command = [str(cli), "app-server", "--stdio", "--strict-config"]
    executable = str(cli)
    if os.name == "nt":
        system = Path(env["SystemRoot"]) / "System32"
        dirs.append(system)
        require(cli.name.lower() in ("codex.exe", "codex.cmd"), "Select a trusted codex.exe or npm codex.cmd")
        if cli.suffix.lower() == ".cmd":
            node = shutil.which("node.exe")
            require(node, "npm codex.cmd requires Node on PATH")
            dirs.insert(0, Path(node).resolve().parent)
            executable = str(system / "cmd.exe")
            env["DWG_CODEX_CMD"] = str(cli)
            command = 'cmd.exe /d /s /v:off /c ""%DWG_CODEX_CMD%" app-server --stdio --strict-config"'
    else:
        dirs.extend((Path("/usr/bin"), Path("/bin")))
    env["PATH"] = os.pathsep.join(map(str, dirs))
    return subprocess.Popen(command, executable=executable, cwd=cwd, env=env, stdin=subprocess.PIPE,
                            stdout=subprocess.PIPE, stderr=subprocess.DEVNULL)


def discover(proc, cwd, view):
    responses = queue.Queue()

    def drain():
        for line in proc.stdout:
            responses.put(line)
        responses.put(None)

    threading.Thread(target=drain, daemon=True).start()

    def rpc(i, method, params):
        packet = {"method": method, "params": params}
        if i:
            packet["id"] = i
        proc.stdin.write((json.dumps(packet) + "\n").encode())
        proc.stdin.flush()
        end = time.monotonic() + 25
        while i:
            line = responses.get(timeout=max(0, end - time.monotonic()))
            require(line, "Codex app-server closed before discovery")
            reply = json.loads(line)
            if reply.get("id") == i:
                require("result" in reply, f"Failed local request {method} ({reply.get('error', {}).get('code')})")
                return reply["result"]

    rpc(1, "initialize", {"capabilities": {"experimentalApi": True}, "clientInfo": {"name": "dwg_discovery", "version": "1"}})
    rpc(None, "initialized", {})
    services = rpc(2, "mcpServerStatus/list", {"detail": "toolsAndAuthOnly", "limit": 32})
    require(not services.get("nextCursor") and [s["name"] for s in services["data"]] == ["plotnib"],
            "Expected one local plotnib server")
    tools = services["data"][0]["tools"]
    require(isinstance(tools, dict) and set(tools) == set(TOOLS)
            and all(t["annotations"]["readOnlyHint"] is True for t in tools.values()),
            "Expected both read-only tools from the local reader")
    skills = rpc(3, "skills/list", {"cwds": [str(cwd)], "forceReload": True})["data"][0]["skills"]
    active = [s for s in skills if s.get("enabled", True) and s["scope"] == "repo"]
    require(len(active) == 1 and active[0]["name"] == "plotnib" and Path(active[0]["path"]) == cwd / SKILL,
            "Expected the copied plotnib repository skill")
    # Start a disposable local context, never a model turn. Codex requires a
    # threadId for the mcpServer/tool/call route.
    ctx = rpc(4, "thread/start", dict(cwd=str(cwd), ephemeral=True,
                                      approvalPolicy="never", sandbox="read-only"))
    thread = ctx["thread"]["id"]
    for i, (method, params) in enumerate([("summary", {}), ("detail", {"number": 1}),
                                          ("summary", {"template": "edits"}),
                                          ("summary", {"template": "reply"})], 5):
        reply = rpc(i, "mcpServer/tool/call", dict(threadId=thread, server="plotnib",
                    tool="dwg_set_" + method, arguments=params))
        require(not reply.get("isError") and len(reply["content"]) == 1 and
                json.loads(reply["content"][0]["text"]) == view.query(method, params),
                f"Unexpected Codex tool result from {method}")


def main():
    parser = argparse.ArgumentParser(description=__doc__, allow_abbrev=False)
    for opt in ("workspace", "out-parent", "codex"):
        parser.add_argument("--" + opt, required=True, type=local)
    args = parser.parse_args()
    require(args.out_parent.is_dir() and not args.out_parent.is_relative_to(args.workspace),
            "Use a dedicated test parent outside the generated workspace")
    config, skill, view = checked(args.workspace)
    with tempfile.TemporaryDirectory(dir=args.out_parent, prefix="dt-discovery-") as name:
        root = Path(name)
        cwd = root / "repo"
        (cwd / SKILL).parent.mkdir(parents=True)
        (cwd / SKILL).write_bytes(skill)
        (root / "codex").mkdir()
        # Simulate the user's choice to trust only this generated temporary
        # fixture. Neither the real profile nor an arbitrary project is trusted.
        (cwd / ".codex").mkdir()
        (cwd / ".codex/config.toml").write_bytes(config)
        key = json.dumps(str(cwd), ensure_ascii=False)
        (root / "codex/config.toml").write_text(
            f'[projects.{key}]\ntrust_level = "trusted"\n', encoding="utf8")
        with launch(args.codex, root, cwd) as proc:
            try:
                discover(proc, cwd, view)
            finally:
                proc.stdin.close()
                try:
                    proc.wait(timeout=8)
                except subprocess.TimeoutExpired:
                    proc.kill()
                    raise
    print("PASS Codex discovered plotnib and called dwg_set_summary and dwg_set_detail")


if __name__ == "__main__":
    try:
        main()
    except (OSError, ValueError, KeyError, IndexError, queue.Empty, subprocess.TimeoutExpired) as exc:
        sys.exit(f"Discovery failed ({type(exc).__name__}) {exc}")
