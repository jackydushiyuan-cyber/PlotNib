"""Prepare one portable PlotNib selection or opt into a native assistant workspace."""
from __future__ import annotations

import argparse
import hashlib
import io
import json
import os
from pathlib import Path
import re
import runpy
import secrets
import stat
import subprocess
import sys
import tempfile


ROOT = Path(__file__).resolve().parents[2]
READER = ROOT / "tools/set-comments/selected.py"
PYTHON = Path(sys.executable).resolve()
selection = runpy.run_path(str(READER))
core = selection["core"]
Invalid, must = core.Invalid, core.must
TOOLS = ["dwg_set_summary", "dwg_set_detail"]
SKILL = ["SKILL.md", "references/assistant.md", "references/office.md",
         "references/plan.md", "references/trial.md"]
NATIVE = ("both", *core.NATIVE_CLIENTS)
WORKSPACE_CHANGED = ("工作区配置、说明或模板缺失或已变化。旧工作区请用原版本工具和原路径核对，"
                     "或从原快照和原意见重新生成工作区。")
START = "先用 dwg_set_summary 查看摘要，再用 dwg_set_detail 查询第 1 条。请列出图名、版本、图元句柄和待核条件。只分析，不修改主稿。"


def folder(value):
    raw = os.fspath(value)
    path = Path(raw)
    must(raw and not raw.startswith(("\\", "//")) and ".." not in path.parts and
         not (path.drive and not path.is_absolute()), "请选择已存在的本机目录。")
    path = path.absolute()
    must(all(v.lower() != ".plotnib" for v in path.parts), "请将会审工作区放在版本库 .plotnib 之外。")
    if os.name == "nt":
        import ctypes
        must(re.fullmatch("[A-Za-z]:", path.drive) and
             ctypes.windll.kernel32.GetDriveTypeW(path.anchor) in (2, 3, 6), "请选择可写的本机磁盘。")
        must(all(":" not in v and not v.endswith((".", " ")) and not core.DEVICE.match(v)
                 for v in path.parts[1:]), "目标目录名无效。")
    for here in (*reversed(path.parents), path):
        attr = here.lstat()
        must(stat.S_ISDIR(attr.st_mode) and not getattr(attr, "st_file_attributes", 0) &
             getattr(stat, "FILE_ATTRIBUTE_REPARSE_POINT", 0x400), "不接受链接或目录重解析点。")
    return path.resolve(strict=True)


def connection(workspace, digest, client):
    must(core.valid_client(client), "需要明确的选区客户端。")
    for path in (PYTHON, READER, workspace):
        must(not re.search(r"[\x00-\x1f\x7f$]|%[^%]+%", str(path)),
             "为防止路径在客户端被替换，请换用不含环境变量或控制符的路径。")
    return dict(command=str(PYTHON), args=["-I", "-B", "-X", "utf8", str(READER), "--client", client,
                "--packet", str(workspace / "selection.json"), "--expect", digest, "serve"], cwd=str(workspace))


def handoff(view, client=core.DEFAULT_CLIENT):
    """Portable data only. Never embed the reader command, paths or the source snapshot."""
    rules = core.parse(READER.with_name("handoff.json").read_bytes())
    core.shape(rules, "rules instructions")
    core.shape(rules["rules"], "reply edits")
    must(all(type(s) is str and s.strip() for s in (rules["instructions"], *rules["rules"].values())))
    templates = {kind: core.handoff(view, client, kind) for kind in ("reply", "edits")}
    return dict(format="plotnib/handoff/1", client=client,
                selection=core.parse(selection["_encode"](view)), templates=templates, **rules)


def clients(client):
    if client == "both":
        return core.NATIVE_CLIENTS
    must(core.valid_client(client),
         "助手标识须以小写字母开头，只含小写英文字母、数字、下划线或短横线，最长 32 位，不能用保留字。")
    return (client,)


def files(workspace, digest, client, view):
    data = {}
    for name in clients(client):
        for kind in core.TEMPLATES:
            packet = core.handoff(view, name, kind)
            data[f"{kind}-{name}.template.json"] = (json.dumps(packet, indent=2) + "\n").encode()
    if client not in NATIVE:
        portable = handoff(view, client)
        service = connection(workspace, digest, client)
        data["handoff.json"] = (core.compact(portable) + "\n").encode()
        data["mcp-stdio.json"] = (json.dumps({k: service[k] for k in ("command", "args")},
                                            ensure_ascii=False, indent=2) + "\n").encode()
        data["README.md"] = (
            f"# PlotNib 选区会审 · {client}\n\n"
            "核对 handoff.json 中的图名、意见和局部图元。只把这一份文件交给所选助手，也可以复制其中的 JSON。"
            "无需安装工具或授权读盘。先说明要核对的意见编号，默认只返回回复。需要副本试改时，请明确说明要改什么。\n\n"
            f"把助手返回的单个 JSON 对象另存为 reply-{client}.json 或 edits-{client}.json。"
            "后续版本可在扩展名前加 -2 等标记，连字符后限 1 到 30 个英文字母、数字或下划线。"
            "保留模板和原选区。在原会审页导入原意见和返回文件，复核后再决定是否试改或合入主稿。"
            "来源标识由助手自报。图纸版本或意见变化后请重新导出。\n\n"
            "## 可选的本机 MCP\n\n"
            "mcp-stdio.json 含本机路径，只供你核对 command 和 args 并手动配置 stdio 客户端，请勿上传。"
            "该读取器只提供 dwg_set_summary 和 dwg_set_detail，限定为此次选区。"
            "使用助手前请核对其余工具及目录访问权限。移动目录或更换工具后请重新生成工作区。\n\n"
            f"选区文件 SHA-256 为 {digest}。\n").encode()
        return data
    if client in ("both", "agy"):
        service = dict(connection(workspace, digest, "agy"), enabledTools=TOOLS, tools={TOOLS[0]: {"eager": True}})
        data[".agents/mcp_config.json"] = (json.dumps({"mcpServers": {"plotnib": service}},
                                                      ensure_ascii=False, indent=2) + "\n").encode()
    if client in ("both", "codex"):
        lines = ["[mcp_servers.plotnib]"] + [
            k + " = " + json.dumps(v, ensure_ascii=False)
            for k, v in dict(connection(workspace, digest, "codex"), enabled_tools=TOOLS).items()]
        data[".codex/config.toml"] = ("\n".join(lines) + "\n").encode()
    for rel in SKILL:
        data[".agents/skills/plotnib/" + rel] = (ROOT / "skills/plotnib" / rel).read_bytes()
    names = {"both": "agy 或 Codex", "codex": "Codex", "agy": "agy"}[client]
    data["README.md"] = (f"# PlotNib 选区会审\n\n在 {names} 中打开本文件所在的目录，核对本机配置后再决定是否信任。"
                         "请仅在自己的工作区使用，留意可能继承的上级项目设置。可把下面这句发给助手。\n\n> " + START +
                         "\n\n## 把回复放回原意见\n\n需要回传时，让助手调用 dwg_set_summary(template=\"reply\")，"
                         "只按返回的 template 和 itemRules 填写 replies。也可以使用自己的 reply-*.template.json，"
                         "在原会审页点“交给助手 → 粘贴结果”就能使用。也可按模板名去掉 .template 另存为 JSON，"
                         "更新时可在扩展名前加 -2 等标记（连字符后用 1 至 30 个英文字母、数字或下划线），保留模板和选区。"
                         "重新打开会审页时先导入原意见。文件内的来源是自报信息，请核实后再用作草稿。"
                         "\n\n## 需要在副本试改时\n\n请先写清编号和目标，再让助手调用 dwg_set_summary(template=\"edits\")，"
                         "按编号调用 dwg_set_detail，最后只返回填好的 template 对象。两项工具足够使用，无需读取目录。"
                         "也可按同一助手的 edits-*.template.json "
                         "生成建议文件，格式见 [会审和试改](.agents/skills/plotnib/references/assistant.md)。"
                         "在新版会审页的“试改”中导入原意见和建议，预览后逐组选用。下载的 JSON 交给 DWGWTAPPLY 创建新副本。"
                         "主稿接收由用户确认。已有的旧版会审页需用新版 DWGSETVIEW 重新导出。"
                         "\n\n这里保存意见正文、图名、版本、底图摘要与选中的二维对象。发送给在线模型前请核对内容。"
                         "两个 MCP 工具只能查询该次选区，其他客户端功能和文件访问权限取决于你的设置。"
                         "如果移动了工具或目录、换了图纸版本或改了批注，请重新生成工作区并开启新会话。"
                         "不要将含本机绝对路径的配置上传到公开仓库。\n\n选区文件 SHA-256 为 " + digest + "。\n").encode()
    return data


def probe(workspace, digest, expected, client, *, launch=False):
    """Verify in memory. Only native setup opts into starting our fixed local reader."""
    if client == "both":
        for name in core.NATIVE_CLIENTS:
            probe(workspace, digest, expected, name, launch=launch)
        return
    messages = [
        ("initialize", dict(protocolVersion=core.PROTOCOL, capabilities={},
                            clientInfo=dict(name="plotnib-setup", version="1"))),
        ("notifications/initialized", {}), ("tools/list", {}),
        ("tools/call", dict(name=TOOLS[0], arguments={})),
        ("tools/call", dict(name=TOOLS[1], arguments={"number": 1})),
        ("tools/call", dict(name=TOOLS[0], arguments=dict(path="ignored"))),
        ("tools/call", dict(name=TOOLS[0], arguments=dict(template="edits", limit=1))),
        ("tools/call", dict(name=TOOLS[0], arguments=dict(template="reply", limit=1))),
    ]
    wire = b""
    for i, (method, params) in enumerate(messages):
        m = dict(jsonrpc="2.0", method=method, params=params)
        if i != 1:
            m["id"] = i
        wire += core.compact(m).encode() + b"\n"
    if launch:
        cfg = connection(workspace, digest, client)
        result = subprocess.run([cfg["command"], *cfg["args"]], cwd=workspace, input=wire, timeout=20,
                                capture_output=True, creationflags=getattr(subprocess, "CREATE_NO_WINDOW", 0))
        must(result.returncode == 0, "无法启动本机选区读取器，请核对工具目录。")
        output = result.stdout
    else:
        raw = core.read_once(str(workspace / "selection.json"), selection["MAX_PACKET"])
        stream = io.BytesIO()
        core.serve(selection["Selected"](raw, digest, client), io.BytesIO(wire), stream)
        output = stream.getvalue()
    replies = [json.loads(line) for line in output.splitlines()]
    must([x["id"] for x in replies] == [0, 2, 3, 4, 5, 6, 7] and
         replies[0]["result"]["protocolVersion"] == core.PROTOCOL and
         replies[1]["result"]["tools"] == [core.tool("summary", client), core.tool("detail")] and
         replies[4]["error"]["code"] == -32602, "本机工具清单或只读校验失败。")
    for msg, op, args in [(replies[2], "summary", {}), (replies[3], "detail", {"number": 1})]:
        must(json.loads(msg["result"]["content"][0]["text"]) == expected.query(op, args),
             "选区工具与输入不一致。")
    for msg, kind in zip(replies[5:], ("edits", "reply")):
        page = json.loads(msg["result"]["content"][0]["text"])
        must(page.get("template") == core.handoff(expected, client, kind) and
             page.get("itemRules") == core.RULES[kind], "本机工具的回传模板不匹配。")


def check_reply(path, client, view):
    # Match the workspace identity first. A hyphen may belong to the ID itself.
    names = "|".join(re.escape(name) for name in clients(client))
    match = re.fullmatch(r"(edits|reply)-(" + names + r")(?:-[0-9A-Za-z_]{1,30})?\.json", path.name)
    must(match, "发现额外文件。复核请用独立工作区，并将其他文件放在外部。")
    answer = core.parse(core.read_once(str(path), core.MIB).removeprefix(b"\xef\xbb\xbf"))
    if match[1] == "edits":
        checker = runpy.run_path(str(ROOT / "tools/assistant/edits.py"))
        try:
            checker["validate"](view, answer, match[2])
        except checker["core"].Invalid as exc:
            raise Invalid(str(exc)) from exc
        return
    core.shape(answer, "format snapshot commentsSha256 client replies")
    must(answer["format"] == "plotnib/set-reply/1" and answer["snapshot"] == view.pin and
         answer["commentsSha256"] == view.notes_pin and answer["client"] == match[2] and
         core.size(answer["replies"], 1, len(view.comments)), "回复与工作区不匹配。")
    seen = set()
    for r in answer["replies"]:
        core.shape(r, "number kind text")
        n, text = r["number"], r["text"]
        must(core.integer(n, 1, len(view.comments)) and n not in seen and
             r["kind"] in ("待核", "建议", "有差异") and isinstance(text, str) and
             0 < len(text) <= 1000 and text.strip() == text and
             not re.search(r"[\x00-\x09\x0b-\x1f\x7f-\x9f\u202a-\u202e\u2066-\u2069\ud800-\udfff]", text),
             "回复编号、类别或文本无效。")
        seen.add(n)


def inherited(workspace):
    # Only look for well-known names. Never open, trust, or load parent settings.
    markers = ("AGENTS.md", "AGENTS.override.md", "GEMINI.md", ".git", ".agents", ".codex")
    return any(os.path.lexists(parent / marker) for parent in workspace.parents for marker in markers)


def verify(workspace, digest, client=None):
    target = folder(workspace)
    if client is None:
        # Older releases generated both native profiles when --client was omitted.
        # Check filenames only. Exact profile bytes and templates are verified below.
        legacy = all(os.path.lexists(target / f"reply-{name}.template.json") for name in core.NATIVE_CLIENTS)
        client = "both" if legacy else core.DEFAULT_CLIENT
    raw = core.read_once(str(target / "selection.json"), selection["MAX_PACKET"])
    view = selection["Selected"](raw, digest)
    expected = files(target, digest, client, view)
    root_names = {"selection.json", *(name.split("/")[0] for name in expected)}
    for path in target.iterdir():
        if path.name not in root_names:
            check_reply(path, client, view)
    # The two client roots must still be our private allow-list. Never copy
    # extra agent instructions, plugin directories or user-owned settings.
    for root in (".agents", ".codex"):
        if not os.path.lexists(target / root):
            continue
        stack = [target / root]
        while stack:
            current = stack.pop()
            folder(current)
            for child in current.iterdir():
                rel = child.relative_to(target).as_posix()
                if any(k.startswith(rel + "/") for k in expected):
                    stack.append(child)
                else:
                    must(rel in expected, "发现额外的助手配置，请重新生成独立工作区。")
    for rel, contents in expected.items():
        name = target / rel
        try:
            folder(name.parent)
            attr = name.lstat()
        except FileNotFoundError:
            raise Invalid(WORKSPACE_CHANGED) from None
        must(stat.S_ISREG(attr.st_mode) and not getattr(attr, "st_file_attributes", 0) & 0x400 and
             attr.st_size == len(contents), WORKSPACE_CHANGED)
        with name.open("rb") as stream:
            opened = os.fstat(stream.fileno())
            must(opened.st_nlink <= 1 and os.path.samestat(attr, opened) and
                 stream.read(len(contents) + 1) == contents and os.fstat(stream.fileno()).st_nlink <= 1,
                 WORKSPACE_CHANGED)
    probe(target, digest, view, client)
    return dict(workspace=str(target), client=client, code=view.code, notes=len(view.comments),
                objects=len(view._rows), parentSettings=inherited(target), packetBytes=len(raw), sha256=digest, tools=TOOLS)


def prepare(snapshot, comments, parent, client=core.DEFAULT_CLIENT):
    clients(client)
    dest = folder(parent)
    raw = selection["pack"](snapshot, comments)
    digest = hashlib.sha256(raw).hexdigest()
    workspace = dest / ("PlotNib-" + secrets.token_hex(8))
    view = selection["Selected"](raw, digest)
    data = files(workspace, digest, client, view)
    with tempfile.TemporaryDirectory(prefix=".plotnib-tmp-", dir=dest) as tmp:
        stage = Path(tmp) / "new"
        stage.mkdir(mode=0o700)
        for rel, contents in {"selection.json": raw, **data}.items():
            name = stage / rel
            name.parent.mkdir(parents=True, exist_ok=True)
            name.write_bytes(contents)
        probe(stage, digest, view, client, launch=client in NATIVE)
        must(not os.path.lexists(workspace), "工作区重名，请重新创建。")
        stage.rename(workspace)
    return verify(workspace, digest, client)


def main(argv=None):
    parser = core.Parser(description=__doc__, allow_abbrev=False)
    parser.add_argument("--snapshot")
    parser.add_argument("--comments")
    parser.add_argument("--parent")
    parser.add_argument("--client", action="append", metavar="ID",
                        help="One client ID (default generic). agy and codex use native profiles, both opts into both.")
    parser.add_argument("--verify", metavar="WORKSPACE")
    parser.add_argument("--expect", metavar="SHA256")
    args = parser.parse_args(argv)
    must(not args.client or len(args.client) == 1, "每个工作区只可指定一次助手标识。")
    client = args.client[0] if args.client else None
    if args.verify:
        must(args.expect and not (args.snapshot or args.comments or args.parent),
             "复核时请只提供工作区、原始选区摘要和客户端类型。")
        return verify(args.verify, args.expect, client)
    must(not args.expect and args.snapshot and args.comments and args.parent, "需要快照、意见和输出父目录。")
    return prepare(args.snapshot, args.comments, args.parent, core.DEFAULT_CLIENT if client is None else client)


if __name__ == "__main__":
    try:
        sys.stdout.buffer.write((core.compact(main()) + "\n").encode())
    except (Invalid, ValueError, OSError, KeyError, IndexError, TypeError, OverflowError, RecursionError,
            MemoryError, subprocess.SubprocessError) as exc:
        error = str(exc) if isinstance(exc, Invalid) else "无法完成本机会审准备。请检查目录、文件和读写权限。"
        sys.stderr.buffer.write((core.compact({"error": error}) + "\n").encode())
        raise SystemExit(2)
