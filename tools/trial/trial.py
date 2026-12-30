"""Select a committed PlotNib baseline and package explicitly nominated JSON proposals.
No drawing, process, command, or network access. The CAD host authorizes each trial.
"""
from __future__ import annotations

import argparse
import json
import math
import os
from pathlib import Path
import re
import stat
import sys

BASE = "plotnib/trial-base/1"
PLAN = "plotnib/1"
TRIAL = "plotnib/trial/1"
MAX_BYTES = 1 << 20
MAX_SHEETS, MAX_SELECTED, MAX_OPS = 500, 32, 500
ASCII_CASE = str.maketrans("abcdefghijklmnopqrstuvwxyz", "ABCDEFGHIJKLMNOPQRSTUVWXYZ")
SHA = re.compile(r"[0-9a-f]{64}")
DEVICE = re.compile(r"(?:con|prn|aux|nul|clock\$|conin\$|conout\$|com[0-9¹²³]|lpt[0-9¹²³])\s*(?:\.|$)", re.I)
UNSAFE = re.compile(r"[\x00-\x1f\x7f-\x9f\u061c\u200e\u200f\u2028-\u202e\u2066-\u2069\ud800-\udfff\ufffe\uffff]")
OPS = {
    "line": "layer a b", "polyline": "layer points closed",
    "circle": "layer center radius", "arc": "layer center radius start end",
    "text": "layer at height rotation text", "insert": "layer block at rotation scale",
    "move": "handle by", "copy": "handle by", "setText": "handle text", "setLayer": "handle layer",
}
FIELDS = {kind: {"op", *names.split()} for kind, names in OPS.items()}
HELP = dict(format="plotnib/trial-help/1", commands=[
    "inspect --base BASE.json [--sheet SHEET.dwg]",
    "make --base BASE.json --title TITLE --drawing SHEET.dwg PLAN.json [--drawing ...]"],
    limits=dict(baseSheets=MAX_SHEETS, selectedSheets=MAX_SELECTED, operations=MAX_OPS, bytes=MAX_BYTES),
    readOnly=True, mergeAuthorized=False, note="Use DWGWTBASE for a reference. DWGWTAPPLY validates a trial on working copies.")


class Invalid(ValueError):
    """Only fixed error codes cross the CLI boundary."""


def require(ok, code):
    if not ok:
        raise Invalid(code)


def fields(obj, keys):
    require(type(obj) is dict and obj.keys() == keys, "invalid_fields")


def unique(pairs):
    obj = {}
    for key, val in pairs:
        require(key not in obj, "duplicate_field")
        obj[key] = val
    return obj


def decimal(token):
    require(len(token) <= 64, "invalid_number")
    value = float(token)
    require(math.isfinite(value) and (value or not re.search("[1-9]", token.lower().split("e")[0])),
            "invalid_number")
    return value


def integer(token):
    require(len(token) <= 20, "invalid_number")
    return int(token)


def parse(raw):
    require(0 < len(raw) <= MAX_BYTES, "input_size")
    try:
        return json.loads(raw.decode("utf-8-sig"), object_pairs_hook=unique, parse_int=integer,
                          parse_float=decimal, parse_constant=decimal)
    except Invalid:
        raise
    except (ValueError, OverflowError, RecursionError):
        raise Invalid("invalid_utf8_json") from None


def read_json(name):
    # Do not resolve redirects or inspect any path contained in JSON.
    require(isinstance(name, str) and name and not name.startswith(("\\", "//")), "local_json_required")
    p = Path(name)
    require(p.suffix.lower() == ".json" and ".." not in p.parts and
            not (p.drive and not p.is_absolute()), "local_json_required")
    p = p.absolute()
    if os.name == "nt":
        import ctypes
        require(re.fullmatch("[A-Za-z]:", p.drive) and
                ctypes.windll.kernel32.GetDriveTypeW(p.anchor) in (2, 3, 5, 6), "local_json_required")
        require(all(":" not in part and not DEVICE.match(part) for part in p.parts[1:]), "local_json_required")
    current = Path(p.anchor)
    for part in p.parts[1:]:
        current /= part
        prior = current.lstat()
        require(not stat.S_ISLNK(prior.st_mode) and
                not getattr(prior, "st_file_attributes", 0) & getattr(stat, "FILE_ATTRIBUTE_REPARSE_POINT", 0x400),
                "link_not_allowed")
    require(stat.S_ISREG(prior.st_mode), "local_json_required")
    require(0 < prior.st_size <= MAX_BYTES, "input_size")
    flags = os.O_RDONLY | getattr(os, "O_BINARY", 0) | getattr(os, "O_NOFOLLOW", 0) | getattr(os, "O_NONBLOCK", 0)
    with os.fdopen(os.open(p, flags), "rb") as f:
        opened = os.fstat(f.fileno())
        require(stat.S_ISREG(opened.st_mode) and os.path.samestat(prior, opened), "input_changed")
        raw = f.read(MAX_BYTES + 1)
        after = os.fstat(f.fileno())
    require(len(raw) == prior.st_size == after.st_size and prior.st_mtime_ns == after.st_mtime_ns, "input_changed")
    return parse(raw)


def text(s, limit):
    require(type(s) is str and s and s == s.strip() and not UNSAFE.search(s)
            and len(s.encode("utf-16-le")) <= limit * 2, "invalid_text")
    return s


def sheet_key(name):
    text(name, 180)
    require(len(name) > 4 and name[-4:].lower() == ".dwg" and not DEVICE.match(name)
            and not any(ch in name for ch in '\\/:*?"<>|'), "invalid_sheet")
    # Unicode casing tables vary across Python and the .NET Framework host.
    # Require the recorded spelling outside ASCII. CAD repeats its own ambiguity check.
    return name.translate(ASCII_CASE)


def sha(s):
    require(type(s) is str and SHA.fullmatch(s), "invalid_baseline")
    return s


def baseline(obj):
    fields(obj, {"format", "project", "code", "drawings"})
    require(obj["format"] == BASE, "invalid_base_format")
    sha(obj["project"])
    code = obj["code"]
    require(type(code) is str and re.fullmatch("p[0-9]{4,8}", code)
            and int(code[1:]) > 0 and code == f"p{int(code[1:]):04d}", "invalid_project_code")
    rows = obj["drawings"]
    require(type(rows) is list and 1 <= len(rows) <= MAX_SHEETS, "invalid_base_count")
    index = {}
    for row in rows:
        fields(row, {"sheet", "base"})
        key = sheet_key(row["sheet"])
        require(key not in index, "duplicate_sheet")
        sha(row["base"])
        index[key] = row
    return index


def target(index, sheet):
    key = sheet_key(sheet)
    require(key in index, "sheet_not_in_base")
    return index[key]


def inspect(base, sheet=None):
    index = baseline(base)
    out = dict(format="plotnib/trial-inspect/1", readOnly=True, mergeAuthorized=False,
               project=base["project"], code=base["code"], count=len(index))
    if sheet is not None:
        out.update(target(index, sheet))
    return out


def number(v, low=-1e9, high=1e9):
    require(type(v) in (int, float) and low <= v <= high, "invalid_number")
    return v


def point(p):
    require(type(p) is list and len(p) == 2, "invalid_point")
    return number(p[0]), number(p[1])


def symbol(name):
    text(name, 120)
    require(name.lower() != "defpoints" and not any(c in name for c in '\\/:;*?"<>|,=\x60'), "invalid_symbol")


def proposal(obj, expected):
    """Mirror the public data subset of Proposal.Parse. CAD revalidates all geometry and entities."""
    fields(obj, {"format", "base", "title", "operations"})
    require(obj["format"] == PLAN, "invalid_plan_format")
    require(sha(obj["base"]) == expected, "drawing_baseline_changed")
    text(obj["title"], 100)
    ops = obj["operations"]
    require(type(ops) is list and 1 <= len(ops) <= MAX_OPS, "invalid_operation_count")
    changed, total = set(), 0
    for op in ops:
        kind = op.get("op") if type(op) is dict else None
        require(type(kind) is str and kind in FIELDS, "invalid_operation")
        fields(op, FIELDS[kind])
        for k in ("layer", "block"):
            if k in op:
                symbol(op[k])
        if "handle" in op:
            h = text(op["handle"], 16)
            require(re.fullmatch(r"[1-9a-fA-F][a-fA-F0-9]{0,15}", h), "invalid_handle")
            h = h.upper()
            require(h not in changed, "duplicate_change_or_late_copy")
            if kind != "copy":
                changed.add(h)
        if "text" in op:
            label = text(op["text"], 240)
            require(not any(part in label for part in ("%<", ">%", "\\", "%%", "{", "}")), "invalid_label")
        if kind == "line":
            require(point(op["a"]) != point(op["b"]), "zero_length")
        elif kind == "polyline":
            pts, closed = op["points"], op["closed"]
            require(type(closed) is bool and type(pts) is list and (3 if closed else 2) <= len(pts) <= 2000,
                    "invalid_polyline")
            total += len(pts)
            require(total <= 20000, "too_many_vertices")
            vertices = [point(p) for p in pts]
            require(all(a != b for a, b in zip(vertices, vertices[1:])) and
                    (not closed or vertices[0] != vertices[-1]), "zero_length")
        elif kind in ("circle", "arc"):
            point(op["center"])
            number(op["radius"], 1e-6, 1e8)
            if kind == "arc":
                require(number(op["start"], 0, 360) % 360 != number(op["end"], 0, 360) % 360, "zero_angle")
        elif kind in ("text", "insert"):
            point(op["at"])
            number(op["rotation"], -360, 360)
            if kind == "text":
                number(op["height"], 1e-5, 1e6)
            else:
                number(op["scale"], 1e-4, 1e4)
        elif kind in ("move", "copy"):
            require(point(op["by"]) != (0, 0), "zero_length")
    return len(ops)


def wire(obj):
    # ASCII JSON is valid UTF-8 and preserves Chinese via standard Unicode escapes.
    result = json.dumps(obj, ensure_ascii=True, allow_nan=False, separators=(",", ":")).encode("ascii")
    require(len(result) <= MAX_BYTES, "output_too_large")
    return result


def make(base, title, drawings):
    index = baseline(base)
    text(title, 140)
    require(1 <= len(drawings) <= MAX_SELECTED, "invalid_selection_count")
    selected, seen = [], set()
    for sheet, name in drawings:
        row = target(index, sheet)
        key = sheet_key(row["sheet"])
        require(key not in seen, "duplicate_sheet")
        seen.add(key)
        selected.append((row, name))
    batch = dict(format=TRIAL, project=base["project"], title=title, drawings=[])
    total, size = 0, len(wire(batch))
    for i, (row, name) in enumerate(selected):
        obj = read_json(name)
        total += proposal(obj, row["base"])
        require(total <= MAX_OPS, "too_many_operations")
        item = dict(sheet=row["sheet"], plan=obj)
        size += len(wire(item)) + int(i > 0)
        require(size <= MAX_BYTES, "output_too_large")
        batch["drawings"].append(item)
    return batch


class Parser(argparse.ArgumentParser):
    def error(self, message):
        raise Invalid("invalid_arguments")


def dispatch(argv):
    if argv in (["-h"], ["--help"]) or len(argv) == 2 and argv[0] in ("inspect", "make") and argv[1] in ("-h", "--help"):
        return HELP
    parser = Parser(prog="trial.py", add_help=False, allow_abbrev=False)
    commands = parser.add_subparsers(dest="command", required=True, parser_class=Parser)
    for name in ("inspect", "make"):
        cmd = commands.add_parser(name, add_help=False, allow_abbrev=False)
        cmd.add_argument("--base", required=True, action="append")
        if name == "inspect":
            cmd.add_argument("--sheet", action="append")
        else:
            cmd.add_argument("--title", required=True, action="append")
            cmd.add_argument("--drawing", nargs=2, action="append", required=True)
    args = parser.parse_args(argv)
    require(len(args.base) == 1, "duplicate_argument")
    if args.command == "inspect":
        require(args.sheet is None or len(args.sheet) == 1, "duplicate_argument")
        return inspect(read_json(args.base[0]), args.sheet[0] if args.sheet else None)
    require(len(args.title) == 1, "duplicate_argument")
    return make(read_json(args.base[0]), args.title[0], args.drawing)


def run(argv):
    try:
        return 0, wire(dispatch(argv))
    except (OSError, ValueError, OverflowError, RecursionError) as exc:
        reason = str(exc) if isinstance(exc, Invalid) else "unavailable_or_invalid_input"
        hint = ("Retry with the exact sheet name in the exported baseline. Only ASCII letters ignore case."
                if reason == "sheet_not_in_base" else "trial.py --help")
        return 2, wire(dict(format="plotnib/trial-error/1", error=reason, hint=hint))


if __name__ == "__main__":
    code, data = run(sys.argv[1:])
    try:
        # No trailing newline. A shell may otherwise add bytes to a full-sized JSON.
        sys.stdout.buffer.write(data)
    except BrokenPipeError:
        sys.exit(0)
    sys.exit(code)
