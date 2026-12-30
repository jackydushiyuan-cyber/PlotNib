"""Convert external suggestions into a pinned, selection-only DWGWTAPPLY proposal.

No write, CAD or model access. Re-open the operator's original snapshot and
comments here. Never derive drawing IDs, versions or units from assistant output.
"""
from __future__ import annotations

import argparse
from pathlib import Path
import runpy
import sys

ROOT = Path(__file__).resolve().parents[2]
selected = runpy.run_path(str(ROOT / "tools/set-comments/selected.py"))
core = selected["core"]
trial = runpy.run_path(str(ROOT / "tools/trial/trial.py"))
must = core.must
FORMAT = "plotnib/set-edits/1"
TITLE = "会审选区试改"


def groups(source, packet, expected=None):
    """Validate the whole return file, including changes not chosen for export."""
    core.shape(packet, "format snapshot commentsSha256 client changes")
    client = packet["client"]
    must(packet["format"] == FORMAT and core.valid_client(client)
         and (expected is None or expected == client), "助手来源或试改文件格式不符。")
    must(packet["snapshot"] == source.pin and packet["commentsSha256"] == source.notes_pin,
         "试改建议与当前快照或意见版本不符。")
    must(core.size(packet["changes"], 1, 500), "每份文件需 1 至 500 项建议。")
    out, seen = {}, set()
    for change in packet["changes"]:
        must(type(change) is dict and change.get("op") in ("move", "copy", "setText"),
             "仅支持平移、复制和替换普通单行文字。")
        kind = change["op"]
        arg = "text" if kind == "setText" else "by"
        core.shape(change, "number sheet op handle " + arg)
        n, sheet, h = change["number"], change["sheet"], change["handle"]
        must(core.integer(n, 1, len(source.comments)) and type(sheet) is str and core.matches(core.HANDLE, h),
             "意见编号、图名或句柄无效。")
        note = source.comments[n-1]
        must(any(s == sheet and handle == h for _, s, handle in note["objects"]),
             "只能修改对应意见明确选中的图元。")
        key = (sheet, h)
        must(key not in seen, "同一图元在一份建议中只能出现一次。")
        seen.add(key)
        t = next(x for x in note["targets"] if x["sheet"] == sheet)
        if t.get("trialBlocked"):
            reason = core.TRIAL_BLOCKS.get(t.get("trialBlock"),
                "整图含不支持的对象、缺少完整轮廓的块或单位不符。请运行 DWGWTSCAN 核对或重新导出。")
            must(False, sheet + "　" + reason)
        row = source.project_row(sheet, h)
        must(t["unit"] == "Millimeters" and not row["locked"] and not row["partial"]
             and "guard" not in row and row["type"] in core.TRIAL_TYPES
             and (row["type"] != "INSERT" or "placement" in row),
             "试改限毫米图中的可编辑普通二维图元。专业对象、轮廓不完整或缺少定位的块请回 CAD 复核。")
        if kind == "setText":
            label = change[arg]
            # The selected packet alone cannot prove equality of a redacted
            # source label. Recheck the exact text when compiling from source.
            same = (source.same_label(sheet, h, label) if hasattr(source, "same_label")
                    else not row.get("truncated") and row.get("text") == label)
            must(row["type"] == "TEXT" and not row.get("textEditBlocked") and row.get("text") and not same and
                 type(label) is str and label.strip("\ufeff") == label,
                 "仅支持确有变化的普通左对齐或正中单行文字。")
        else:
            must(core.size(change[arg], 2, 2) and all(type(v) is int for v in change[arg]),
                 "请用两个整数表示毫米位移。")
        op = {"op": kind, "handle": h, arg: change[arg]}
        out.setdefault(n, []).append((sheet, t["base"], op))
    return out


def compile_groups(source, all_groups, take):
    """At most one suggestion per note. Preserve a group's full operation list."""
    plans, seen = {}, set()
    must(take and len(take) <= 60, "请选用至少一组建议。")
    for n in sorted(take):
        source_groups = all_groups.get(take[n], {})
        must(n in source_groups, "选取的助手文件缺少该条建议。")
        for sheet, sha, op in source_groups[n]:
            key = sheet, op["handle"]
            must(key not in seen, "同一图元被多组选中，请保留其中一组。")
            seen.add(key)
            plan = plans.setdefault(sheet, dict(format=trial["PLAN"], base=sha, title=TITLE, operations=[]))
            plan["operations"].append(op)
    must(len(seen) <= trial["MAX_OPS"], "合计不能超过 500 项操作。")
    data = {"format": trial["TRIAL"], "project": source.project, "title": TITLE, "drawings": []}
    base = dict(format=trial["BASE"], project=source.project, code=source.code,
                drawings=[dict(sheet=k, base=v["base"]) for k, v in plans.items()])
    try:
        trial["baseline"](base)
        for sheet, plan in plans.items():
            trial["proposal"](plan, plan["base"])
            data["drawings"].append(dict(sheet=sheet, plan=plan))
        return trial["wire"](data)
    except trial["Invalid"] as exc:
        raise core.Invalid("试改字段、文字、位移或项目版本无效。请检查后再试。") from exc


def validate(source, packet, client=None):
    items = groups(source, packet, client)
    name = packet["client"]
    compile_groups(source, {name: items}, {n: name for n in items})
    return items


def main(argv=None):
    parser = core.Parser(description=__doc__, allow_abbrev=False)
    single = ("snapshot", "comments", *core.NATIVE_CLIENTS)
    for key in single:
        parser.add_argument("--" + key, action="append", required=key in ("snapshot", "comments"))
    parser.add_argument("--proposal", action="append", default=[], metavar="FILE",
                        help="One set-edits/1 file per client. Repeat to compare several sources.")
    parser.add_argument("--take", action="append", nargs=2, default=[], metavar=("CLIENT", "NOTE"),
                        help="Choose one note from one source. Omit only for a single file to take all its notes.")
    args = parser.parse_args(argv)
    must(all(len(getattr(args, key) or []) <= 1 for key in single), "每类输入只能指定一个文件。")
    inputs = [(name, path) for name in core.NATIVE_CLIENTS for path in getattr(args, name) or ()]
    inputs.extend((None, path) for path in args.proposal)
    must(inputs, "请至少提供一份试改建议。")
    source = core.Snapshot.open(args.snapshot[0], args.comments[0])
    packets, take = {}, {}
    for expected, path in inputs:
        packet = core.parse(core.read_once(path, core.MIB).removeprefix(b"\xef\xbb\xbf"))
        items = validate(source, packet, expected)
        client = packet["client"]
        must(client not in packets, "同一来源只能提供一份试改建议。")
        packets[client] = items
    if not args.take:
        must(len(packets) == 1, "多份建议请用 --take CLIENT NOTE 逐组选用。")
        client, items = next(iter(packets.items()))
        take = {number: client for number in items}
    for client, num in args.take:
        must(client in packets and num.isascii() and num.isdecimal() and 1 <= len(num) <= 2 and
             not num.startswith("0") and int(num) not in take, "选用的意见重复、编号无效或没有对应助手文件。")
        take[int(num)] = client
    return compile_groups(source, packets, take)


if __name__ == "__main__":
    try:
        sys.stdout.buffer.write(main())
    except (ValueError, TypeError, OSError, OverflowError, RecursionError, MemoryError, KeyError, IndexError) as exc:
        reason = str(exc) if isinstance(exc, core.Invalid) else "无法检查试改建议，请确认文件可读且内容正确。"
        sys.stderr.buffer.write((core.compact({"error": reason}) + "\n").encode())
        sys.exit(2)
