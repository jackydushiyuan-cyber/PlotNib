"""Pack a verified comment selection locally. Serve only one digest-pinned selection."""
from __future__ import annotations

import argparse
import hashlib
import importlib.util
import os
from pathlib import Path
import sys


# Resolve the trusted companion next to this script, even with python -I.
# Neither input JSON nor the caller's working directory controls module lookup.
_spec = importlib.util.spec_from_file_location("_dwg_comments", Path(__file__).with_name("comments.py"))
core = importlib.util.module_from_spec(_spec)
_spec.loader.exec_module(core)
Invalid, must = core.Invalid, core.must
FORMAT = "plotnib/set-selection/1"
MAX_PACKET = 4 * core.MIB
TOO_LARGE = "选区包超过 4 MiB，请减少选中图元或分批导出意见。"


def _encode(source):
    # Encounter order makes the packet stable across PYTHONHASHSEED values.
    # Different sheets can use the same handle. Repeated notes share geometry.
    sheets, seen, comments = {}, set(), []
    left = MAX_PACKET
    for note in source.comments:
        targets = []
        for t in note["targets"]:
            name = t["sheet"]
            targets.append(dict(sheet=name, version=t["version"], base=t["base"], handles=[]))
            if name not in sheets:
                sheets[name] = dict(sheet=name, version=t["version"], base=t["base"],
                                    unit=t["unit"], objects=[])
                if t.get("trialBlocked"):
                    sheets[name]["trialBlocked"] = True
                    if "trialBlock" in t:
                        sheets[name]["trialBlock"] = t["trialBlock"]
        for i, name, h in note["objects"]:
            targets[i - 1]["handles"].append(h)
            if (name, h) not in seen:
                row = source.project_row(name, h)
                left -= len(core.compact(row).encode("utf-8"))
                must(left >= 0, TOO_LARGE)
                seen.add((name, h))
                sheets[name]["objects"].append(row)
        comments.append(dict(number=note["number"], text=note["text"], targets=targets))
    data = dict(format=FORMAT, project=source.project, code=source.code, snapshot=source.pin,
                commentsSha256=source.notes_pin, comments=comments, sheets=list(sheets.values()))
    raw = core.compact(data).encode("utf-8")
    must(len(raw) <= MAX_PACKET, TOO_LARGE)
    return raw


def pack(snapshot_path, comments_path):
    """Return JSON bytes. The trusted launcher stores the bytes and pins SHA-256 separately."""
    try:
        return _encode(core.Snapshot.open(os.fspath(snapshot_path), os.fspath(comments_path)))
    except OSError:
        raise Invalid("无法读取本机快照或意见文件。") from None


def _visible(value, limit, allow_empty=False):
    must(type(value) is str and (allow_empty or core.label(value, limit + 1))
         and core.display(value, limit) == value, "选区文字超长或含未处理的内容。")


def _row(row):
    core.shape(row, "h type layer locked partial sketch", "block text placement measure truncated guard textEditBlocked")
    must("textEditBlocked" not in row or (row["type"] == "TEXT" and row["textEditBlocked"] is True))
    core.check_guard(row)
    must(core.matches(core.HANDLE, row["h"]) and type(row["locked"]) is bool
         and type(row["partial"]) is bool and row.get("truncated", True) is True)
    _visible(row["type"], 64)
    _visible(row["layer"], 100)
    for field, limit in (("block", 120), ("text", 160)):
        if field in row:
            _visible(row[field], limit, allow_empty=True)
    if "measure" in row:
        must(core.finite(row["measure"]))
    if "placement" in row:
        q = row["placement"]
        must(row["type"] == "INSERT" and row.get("block") and core.size(q, 4, 4) and
             all(map(core.finite, q)) and .0001 <= q[2] <= 10000 and abs(q[3]) <= 360.000001)
    must(core.size(row["sketch"], 1, 8), "选区简图数量无效。")
    for part in row["sketch"]:
        must(core.size(part, 4, 17) and core.integer(part[0], 0, 4))
        if part[0] == 4:
            # Text primitives retain geometry only, never embedded block text.
            must(len(part) == 5 and all(map(core.finite, part)) and row.get("truncated") is True)
        else:
            must(core.part_ok(part))
        must(all(v == core.number(v) for v in part), "选区简图精度无效。")


class Selected:
    """Use the original query, paging, output limits and MCP implementation."""
    query = core.Snapshot.query

    def __init__(self, raw, expect, client=None):
        must(client is None or core.valid_client(client), "不支持该选区客户端。")
        self.template_client = client
        must(type(raw) is bytes and 0 < len(raw) <= MAX_PACKET, TOO_LARGE)
        must(core.matches(core.HASH, expect) and hashlib.sha256(raw).hexdigest() == expect,
             "选区包摘要不符，请通过本机生成器重新导出并重启会话。")
        data = core.parse(raw)
        core.shape(data, "format project code snapshot commentsSha256 comments sheets")
        self.project, self.code = data["project"], data["code"]
        self.pin, self.notes_pin = data["snapshot"], data["commentsSha256"]
        must(data["format"] == FORMAT and core.matches(core.CODE, self.code) and int(self.code[1:]) > 0
             and all(core.matches(core.HASH, k) for k in (self.project, self.pin, self.notes_pin))
             and core.size(data["sheets"], 1, 8), "选区版本、项目、摘要或图纸数量无效。")
        wanted = core.requested(data)
        self._rows = {}
        names, sheets = set(), {}
        for s in data["sheets"]:
            core.shape(s, "sheet version base unit objects", "trialBlocked trialBlock")
            must("trialBlocked" not in s or s["trialBlocked"] is True)
            core.check_trial_block(s)
            must("trialBlock" not in s or s.get("trialBlocked") is True, "选区图纸的试改限制不完整。")
            name = s["sheet"]
            key = core.sheet_key(name)
            must(key not in names and name in wanted and core.integer(s["version"])
                 and core.matches(core.HASH, s["base"]), "选区图纸身份不匹配。")
            _visible(s["unit"], 64)
            must(bool(s["unit"].strip()), "选区单位不能为空白，请重新从本机导出。")
            names.add(key)
            sheets[name] = s
            count = len(wanted[name])
            must(core.size(s["objects"], count, count), "选区对象数量不符。")
            for row in s["objects"]:
                _row(row)
                h = row["h"]
                must(h in wanted[name] and (name, h) not in self._rows, "选区包含未引用或重复的图元。")
                self._rows[name, h] = row
        must(sheets.keys() == wanted.keys(), "选区缺少关联图纸。")

        self.comments, self.summaries = [], []
        for item in data["comments"]:
            number, text = item["number"], item["text"]
            _visible(text, 1000, allow_empty=True)  # requested already validated the multiline comment.
            targets, objects = [], []
            for i, t in enumerate(item["targets"], 1):
                name = t["sheet"]
                s = sheets[name]
                must(core.integer(t["version"]) and t["version"] == s["version"] and t["base"] == s["base"],
                     "选区图纸版本或摘要不符。")
                targets.append(dict(sheet=name, version=s["version"], base=s["base"],
                                    unit=s["unit"], count=len(t["handles"])))
                if s.get("trialBlocked"):
                    targets[-1]["trialBlocked"] = True
                    if "trialBlock" in s:
                        targets[-1]["trialBlock"] = s["trialBlock"]
                objects.extend((i, name, h) for h in t["handles"])
            self.comments.append(dict(number=number, text=text, targets=targets, objects=objects))
            self.summaries.append(dict(number=number, text=core.display(text, 72),
                                       targets=[dict(sheet=t["sheet"], count=t["count"]) for t in targets]))

    def project_row(self, sheet, handle):
        return self._rows[sheet, handle]


def main(argv=None):
    parser = core.Parser(prog="selected.py", description=__doc__, allow_abbrev=False)
    parser.add_argument("--packet", required=True, action="append", help="One local selection JSON.")
    parser.add_argument("--expect", required=True, action="append", help="Pinned lowercase SHA-256.")
    parser.add_argument("--client", action="append", help="Bind inline templates to one lowercase client ID.")
    options = parser.add_subparsers(dest="command", required=True, parser_class=core.Parser)
    for name in ("summary", "detail"):
        sub = options.add_parser(name, allow_abbrev=False)
        if name == "detail":
            sub.add_argument("--number", type=int, required=True)
        else:
            sub.add_argument("--template", choices=core.TEMPLATES, action="append", default=argparse.SUPPRESS)
        sub.add_argument("--offset", type=int, default=0)
        sub.add_argument("--limit", type=int, default=argparse.SUPPRESS)
    options.add_parser("serve", allow_abbrev=False, help="Read-only MCP over stdio.")
    args = vars(parser.parse_args(argv))
    paths, pins = args.pop("packet"), args.pop("expect")
    must(len(paths) == len(pins) == 1 and core.matches(core.HASH, pins[0]), "需要单个选区包和小写 SHA-256。")
    clients = args.pop("client")
    must(not clients or (len(clients) == 1 and core.valid_client(clients[0])), "只可绑定一个有效的助手标识。")
    if "template" in args:
        must(len(args["template"]) == 1, "仅允许指定一个模板。")
        args["template"] = args["template"][0]
    view = Selected(core.read_once(paths[0], MAX_PACKET), pins[0], clients[0] if clients else None)
    command = args.pop("command")
    if command == "serve":
        core.serve(view, sys.stdin.buffer, sys.stdout.buffer)
    else:
        sys.stdout.buffer.write(core.compact(view.query(command, args)).encode("utf-8") + b"\n")


if __name__ == "__main__":
    try:
        main()
    except (Invalid, OSError, ValueError, OverflowError, RecursionError, MemoryError) as exc:
        message = str(exc) if isinstance(exc, Invalid) else "读取本机选区包失败，请核对输入。"
        sys.stderr.buffer.write((core.compact({"error": message}) + "\n").encode("utf-8"))
        raise SystemExit(2)
