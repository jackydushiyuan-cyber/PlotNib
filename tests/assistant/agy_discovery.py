"""Test a freshly generated synthetic fixture. No login, network session or installation."""
from __future__ import annotations

import argparse
import json
import os
from pathlib import Path
import runpy
import subprocess
import sys
import tempfile


ROOT = Path(__file__).resolve().parents[2]
API = runpy.run_path(str(ROOT / "tools/assistant/prepare.py"))


def main():
    parser = argparse.ArgumentParser(description=__doc__, allow_abbrev=False)
    parser.add_argument("--workspace", type=Path, required=True)
    parser.add_argument("--expect", required=True)
    parser.add_argument("--client", choices=("agy", "both"), default="both")
    parser.add_argument("--agy", required=True, type=Path, help="Trusted local agy executable")
    parser.add_argument("--out-parent", type=Path, required=True)
    args = parser.parse_args()
    cli = args.agy.resolve(strict=True)
    if (not args.agy.is_absolute() or cli.name.lower() not in ("agy", "agy.exe") or
            not cli.is_file() or str(cli).startswith(("\\", "//"))):
        raise ValueError("Select a trusted local agy executable")
    folder = API["folder"]
    work = folder(args.workspace)
    parent = folder(args.out_parent)
    if parent.is_relative_to(work):
        raise ValueError("Use a separate test parent")
    API["verify"](work, args.expect, args.client)
    with tempfile.TemporaryDirectory(dir=parent, prefix="dt-agy-") as t:
        root = Path(t)
        profile = root / "profile"
        profile.mkdir()
        plugin = root / "plotnib"
        plugin.mkdir()
        # Test the shipped skill and config in an ephemeral plugin wrapper;
        # listing global plugins would not test workspace-local MCP.
        (plugin / "plugin.json").write_text(json.dumps(dict(name="plotnib", version="1.0.0",
                                                 description="Read-only local CAD review.")), "utf8")
        for rel in ["mcp_config.json", *("skills/plotnib/" + rel for rel in API["SKILL"])]:
            target = plugin / rel
            target.parent.mkdir(exist_ok=True, parents=True)
            target.write_bytes((work / ".agents" / rel).read_bytes())
        env = {k: os.environ[k] for k in ("SystemRoot", "WINDIR", "SystemDrive", "PATHEXT",
                                         "PROCESSOR_ARCHITECTURE", "ComSpec", "PATH") if k in os.environ}
        env.update({k: str(profile) for k in ("HOME", "USERPROFILE", "APPDATA", "LOCALAPPDATA",
                    "XDG_CONFIG_HOME", "XDG_CACHE_HOME", "TEMP", "TMP", "TMPDIR")})
        env.update({k: "http://127.0.0.1:9" for k in ("HTTP_PROXY", "HTTPS_PROXY", "ALL_PROXY")})
        cmd = [str(cli), "plugin", "validate", str(plugin), "--strict", "--json"]
        process = subprocess.run(cmd, env=env, cwd=root, capture_output=True, timeout=25)
        data = json.loads(process.stdout)
        counts = data["components"]
        if process.returncode or counts["mcpServers"] != 1 or counts["skills"] != 1:
            raise ValueError("agy rejected the isolated plugin or found unexpected components")
    print("PASS agy strict plugin validation (1 skill, 1 service) and separate local stdio probe")


if __name__ == "__main__":
    try:
        main()
    except (OSError, ValueError, TypeError, KeyError, IndexError, subprocess.SubprocessError) as exc:
        sys.exit("Discovery failed: " + str(exc))
