"""Read a single committed PlotNib window-review JSON. No drawing or network I/O."""
from __future__ import annotations

import argparse
from collections import Counter, deque
import hashlib
import json
import math
import os
from pathlib import Path
import re
import stat
import sys
import time


FORMAT = "plotnib/window-review/1"
EVIDENCE = "plotnib/window-evidence/1"
MAX_FILE = 24 * 1024 * 1024
MAX_ROWS = 100_000
MAX_PAGE = 8
MAX_TASKS = 5
HASH = re.compile(r"[0-9a-f]{64}")
HANDLE = re.compile(r"[1-9A-F][0-9A-F]{0,15}")
ASCII_CASE = str.maketrans("abcdefghijklmnopqrstuvwxyz", "ABCDEFGHIJKLMNOPQRSTUVWXYZ")
DEVICE = re.compile(r"(?:con|prn|aux|nul|clock\$|conin\$|conout\$|com[0-9¹²³]|lpt[0-9¹²³])\s*(?:\.|$)", re.I)
CODE = re.compile(r"p[0-9]{4,8}")
PREVIEW = {"exact", "boundary", "review", "ambiguous", "unmatched", "blocked", "unsupported"}
AUDIT = {"current", "boundary", "conflict", "drift", "recheck", "missing", "unsupported"}
STATUS = sorted(PREVIEW | AUDIT)
TOP = frozenset("Format Mode ProjectId Code LinkHead ReadOnly Rows Sheets Warnings".split())
ROW = frozenset(("PlanName FrontName PlanHandle FrontHandle Status Reason Scope Link "
                 "Plan Front OldPlan OldFront Stale PlanAxis FrontAxis").split())
EXTRA = frozenset("PlanLabel FrontLabel Inherited SourceHeadId".split())
MAX_LINE = 64 * 1024
PROTOCOL = "2025-11-25"


class Invalid(ValueError):
    """Only static diagnostics can cross the CLI/MCP boundary."""


def require(ok, message="Malformed or incompatible review report."):
    if not ok:
        raise Invalid(message)


def fields(item, required, extra=frozenset()):
    require(type(item) is dict and required <= item.keys() <= required | extra)


def clean(text, limit, nullable=False):
    if nullable and text is None:
        return
    require(type(text) is str and len(text) <= limit and not re.search(
        r"[\x00-\x1f\x7f-\x9f\ud800-\udfff\u2028\u2029]", text))


def is_sha(v):
    return type(v) is str and HASH.fullmatch(v) is not None


def as_number(v, bound=1e11):
    require(type(v) in (float, int) and -bound <= v <= bound)


def unique_dict(pairs):
    out = {}
    for key, val in pairs:
        require(key not in out, "Duplicate JSON field.")
        out[key] = val
    return out


def parse_int(s):
    require(len(s) <= 20)
    return int(s)


def parse_float(s):
    require(len(s) <= 64)
    v = float(s)
    require(math.isfinite(v))
    return v


def parse(raw):
    # A sparse report contains relatively few containers per byte. Bound the
    # expansion cost of pathological arrays before constructing Python objects.
    require(raw.count(b"{") + raw.count(b"[") <= 500_000 and raw.count(b",") <= 3_000_000,
            "JSON structure exceeds this review profile.")
    # The JSON decoder's nesting guard differs across Python versions. Ignore
    # delimiters in quoted strings, including escaped quotes and backslashes.
    depth, quoted, escaped_at = 0, False, -1
    for match in re.finditer(rb'[][{}"\\]', raw):
        if match.start() == escaped_at:
            continue
        token = match[0]
        if token == b'"':
            quoted = not quoted
        elif quoted:
            if token == b'\\':
                escaped_at = match.end()
        elif token in (b"[", b"{"):
            depth += 1
            require(depth <= 32, "JSON nesting exceeds this review profile.")
        else:
            depth -= 1
            require(depth >= 0)
    try:
        return json.loads(raw.decode("utf-8"), object_pairs_hook=unique_dict, parse_int=parse_int,
                          parse_float=parse_float, parse_constant=parse_float)
    except (ValueError, RecursionError, OverflowError):
        raise Invalid("Invalid UTF-8 JSON, duplicate field or invalid number.") from None


def compact(value):
    return json.dumps(value, ensure_ascii=True, allow_nan=False, separators=(",", ":"))


def read_once(name):
    """Read only the nominated local regular file, never a referenced drawing."""
    require(type(name) is str and name and not name.startswith(("\\", "//")), "Use a local JSON file.")
    p = Path(name)
    require(p.suffix.lower() == ".json" and ".." not in p.parts and
            not (p.drive and not p.is_absolute()), "Use a direct path to a JSON file.")
    p = p.absolute()
    if os.name == "nt":
        import ctypes
        require(re.fullmatch("[A-Za-z]:", p.drive) and
                ctypes.windll.kernel32.GetDriveTypeW(p.anchor) in (2, 3, 5, 6), "Use a local drive.")
        require(all(":" not in s and not DEVICE.match(s) for s in p.parts[1:]), "Invalid filename.")
    current = Path(p.anchor)
    for part in p.parts[1:]:
        current /= part
        prior = current.lstat()
        require(not stat.S_ISLNK(prior.st_mode) and
                not getattr(prior, "st_file_attributes", 0) & getattr(stat, "FILE_ATTRIBUTE_REPARSE_POINT", 0x400),
                "Links and reparse points are not supported.")
    require(stat.S_ISREG(prior.st_mode) and 0 < prior.st_size <= MAX_FILE,
            "A regular JSON report of at most 24 MiB is required.")
    flags = os.O_RDONLY | getattr(os, "O_BINARY", 0) | getattr(os, "O_NOFOLLOW", 0) | getattr(os, "O_NONBLOCK", 0)
    with os.fdopen(os.open(p, flags), "rb") as file:
        opened = os.fstat(file.fileno())
        require(stat.S_ISREG(opened.st_mode) and os.path.samestat(prior, opened), "Report changed during open.")
        raw = file.read(MAX_FILE + 1)
        after = os.fstat(file.fileno())
    require(len(raw) == prior.st_size == after.st_size and prior.st_mtime_ns == after.st_mtime_ns,
            "Report changed during read.")
    digest = hashlib.sha256(raw).hexdigest()
    obj = parse(raw)
    canonical = re.fullmatch(r"windows-(p[0-9]{4,8})-([0-9a-f]{16})\.json", p.name)
    if canonical:
        require(type(obj) is dict and digest.startswith(canonical[2]) and obj.get("Code") == canonical[1],
                "Report differs from its exported filename.")
    return obj, digest


def check_axis(axis):
    fields(axis, {"Degrees", "X", "Y"})
    as_number(axis["Degrees"], 360)
    as_number(axis["X"], 1e10)
    as_number(axis["Y"], 1e10)


def check_measure(m):
    fields(m, {"Left", "Right", "Divisions"})
    as_number(m["Left"])
    as_number(m["Right"])
    require(m["Right"] - m["Left"] > 0.01)
    cuts = m["Divisions"]
    if cuts is not None:
        require(type(cuts) is list and len(cuts) <= 64)
        last = 0
        for v in cuts:
            as_number(v, 1)
            require(last < v < 1)
            last = v


def check_name(name):
    clean(name, 180)
    require(len(name) > 4 and len(name.encode("utf-16-le")) <= 360
            and name[-4:].lower() == ".dwg" and name.strip() == name
            and not re.search(r'[<>:"/\\|?*\u061c\u200e\u200f\u202a-\u202e\u2066-\u2069\ufeff\ufffe\uffff]', name)
            and not DEVICE.match(name), "Invalid DWG identifier.")


def same(a, b, key):
    if key == "Divisions":
        return a is not None and b is not None and len(a) == len(b) and all(
            abs(x - y) <= 1e-5 for x, y in zip(a, b))
    return abs(a - b) <= .01


def measured(m):
    return None if m is None else dict(m, Width=m["Right"] - m["Left"])


def audit_status(row):
    """Mirror WindowReviewModel.Compare for readable registered geometry."""
    a, b, old_a, old_b = [measured(row[k]) for k in ("Plan", "Front", "OldPlan", "OldFront")]
    unknown = any(m["Divisions"] is None for m in (a, b, old_a, old_b))
    changed = mismatch = False
    for key in ("Left", "Width", "Right", "Divisions"):
        if key == "Divisions" and unknown:
            # Missing historical measurements prevent attribution to either
            # change, but must not conceal a known disagreement in the two views.
            if (a[key] is not None and b[key] is not None and not same(a[key], b[key], key)):
                mismatch = True
            continue
        x = not same(old_a[key], a[key], key)
        y = not same(old_b[key], b[key], key)
        changed = changed or x or y
        if not same(a[key], b[key], key):
            if x and y and same(old_a[key], old_b[key], key):
                return "conflict"
            mismatch = True
    if mismatch:
        return "drift"
    if row["Stale"] or changed:
        return "recheck"
    return "boundary" if unknown else "current"


def validate_row(r, mode, aliases, endpoints, links):
    fields(r, ROW, EXTRA)
    linked = mode == "links"
    status = r["Status"]
    require(type(status) is str and status in (AUDIT if linked else PREVIEW))
    require(type(r["Stale"]) is bool and type(r.get("Inherited", False)) is bool)
    clean(r["Reason"], 4096)
    clean(r["Scope"], 64, nullable=True)
    for key in ("PlanLabel", "FrontLabel"):
        clean(r.get(key), 1024, nullable=True)
    inherited = r.get("Inherited", False)
    require(is_sha(r.get("SourceHeadId")) if inherited else r.get("SourceHeadId") is None)
    if linked:
        require(is_sha(r["Link"]) and r["Link"] not in links)
        links.add(r["Link"])
    else:
        require(not inherited and not r["Stale"] and r["Link"] is None)
    p, f = r["PlanName"], r["FrontName"]
    require(type(p) is str and type(f) is str and p in aliases and f in aliases and p != f)
    group = tuple(sorted((aliases[p], aliases[f])))
    require(r["PlanHandle"] is not None or r["FrontHandle"] is not None)
    unknown_reg = linked and status == "unsupported" and r["Stale"] and r["Scope"] is None
    if not unknown_reg:
        require(r["Scope"] and r["Scope"].strip())
    for side in ("Plan", "Front"):
        handle, value, old, axis = (r[side + "Handle"], r[side], r["Old" + side], r[side + "Axis"])
        if handle is None:
            require(not linked and value is None)
        else:
            require(type(handle) is str and HANDLE.fullmatch(handle))
            identity = group, aliases[r[side + "Name"]], handle
            require(identity not in endpoints, "Duplicate drawing reference in a pair.")
            endpoints.add(identity)
        if value is not None:
            check_measure(value)
        if unknown_reg:
            require(old is None and axis is None and value is None)
        else:
            # An unpaired front on a multi-row wall has no single plan axis.
            if not (side == "Plan" and handle is None and axis is None):
                check_axis(axis)
            if linked:
                check_measure(old)
            else:
                require(old is None)
    a, b = r["Plan"], r["Front"]
    if linked:
        if status in ("missing", "unsupported"):
            require(a is None or b is None)
        else:
            require(a is not None and b is not None and audit_status(r) == status,
                    "Status and measured evidence do not agree.")
    elif status in ("exact", "boundary", "review"):
        require(a is not None and b is not None)
        gap = max(abs(a[k] - b[k]) for k in ("Left", "Right"))
        require(gap <= 300 and min(a["Right"], b["Right"]) > max(a["Left"], b["Left"]))
        aligned = gap <= .01 and same(a["Right"] - a["Left"], b["Right"] - b["Left"], "Width")
        if a["Divisions"] is None or b["Divisions"] is None:
            require(status == ("boundary" if aligned else "review"))
        else:
            strict = aligned and same(a["Divisions"], b["Divisions"], "Divisions")
            require(status == ("exact" if strict else "review"))
    else:
        require((r["PlanHandle"] is None) != (r["FrontHandle"] is None))
        require((a is None and b is None) == (status == "unsupported"))


def validate(doc):
    fields(doc, TOP)
    require(doc["Format"] == FORMAT and doc["ReadOnly"] is True)
    mode, code, head = doc["Mode"], doc["Code"], doc["LinkHead"]
    require(mode in ("links", "suggestions") and is_sha(doc["ProjectId"]) and (head == "" or is_sha(head)))
    require(type(code) is str and CODE.fullmatch(code) and int(code[1:]) > 0 and code == f"p{int(code[1:]):04d}")
    require(type(doc["Warnings"]) is list and len(doc["Warnings"]) <= 1024)
    for text in doc["Warnings"]:
        clean(text, 4096)
    sheets = doc["Sheets"]
    require(type(sheets) is list and len(sheets) <= 500 and (mode != "suggestions" or len(sheets) == 2))
    aliases, seen_names, hashes = {}, set(), {}
    for i, entry in enumerate(sheets, 1):
        fields(entry, {"Key", "Value"})
        key = entry["Key"]
        check_name(key)
        # Reject ASCII case aliases without folding distinct drawings such as
        # SS.dwg and ß.dwg. A row must use the exact spelling in the report.
        comparison = key.translate(ASCII_CASE)
        require(is_sha(entry["Value"]) and comparison not in seen_names)
        seen_names.add(comparison)
        aliases[key] = symbol = f"S{i}"
        hashes[symbol] = entry["Value"]
    require(type(doc["Rows"]) is list and len(doc["Rows"]) <= MAX_ROWS)
    endpoints, links, sources = set(), set(), set()
    for row in doc["Rows"]:
        validate_row(row, mode, aliases, endpoints, links)
        if row.get("Inherited"):
            sources.add(row["SourceHeadId"])
        elif mode == "links":
            require(head != "", "Missing local registration head.")
    require(len(sources) <= 1)
    return aliases, hashes


ACTIONS = {
    "exact": "confirm_correspondence",
    "review": "compare_offsets_and_divisions",
    "boundary": "verify_missing_divisions",
    "ambiguous": "choose_between_candidates",
    "unmatched": "inspect_unpaired_geometry",
    "blocked": "inspect_other_view",
    "unsupported": "inspect_in_native_host",
    "conflict": "compare_both_changes_with_baseline",
    "drift": "check_view_consistency",
    "recheck": "verify_changed_version",
    "missing": "inspect_deleted_or_rebuilt_geometry",
}


class Snapshot:
    """Immutable by convention. No file access occurs after construction."""
    def __init__(self, path, expected=None):
        doc, self.digest = read_once(path)
        require(expected is None or (is_sha(expected) and expected == self.digest), "Snapshot hash mismatch.")
        self.aliases, self.hashes = validate(doc)
        self.baseline = {k: doc[k] for k in ("Code", "Mode", "ProjectId", "LinkHead")}
        self.baseline["ReportSha256"] = self.digest
        self.warning_count = len(doc["Warnings"])
        self.rows = doc["Rows"]
        self.counts = Counter(row["Status"] for row in self.rows)
        self.pending = len(self.rows) - self.counts["current"]

    def envelope(self, keys):
        return dict(Format=EVIDENCE, ReadOnly=True, Units="mm", Scope="saved_report_only",
                    Baseline=dict(self.baseline, Sheets={k: self.hashes[k] for k in sorted(keys, key=lambda k: int(k[1:]))}),
                    WarningCount=self.warning_count)

    def evidence(self, index, task):
        r = self.rows[index]
        item = {"Row": index + 1, "Status": r["Status"], "Stale": r["Stale"],
                "Inherited": r.get("Inherited", False), "SourceHeadId": r.get("SourceHeadId"),
                "Link": r["Link"]}
        for role in ("Plan", "Front"):
            item[role] = {"Sheet": self.aliases[r[role + "Name"]], "Handle": r[role + "Handle"],
                          "Current": measured(r[role]), "Baseline": measured(r["Old" + role])}
            if not task:
                item[role]["Axis"] = r[role + "Axis"]
        if task:
            item["Review"] = ACTIONS[r["Status"]]
            item["VerifyIdentityFirst"] = (r["Stale"] or r["Link"] is None or
                                           r["Status"] in ("missing", "unsupported", "boundary"))
        return item

    def query(self, command, args):
        require(command in PARAMETERS and type(args) is dict, "Unknown operation or invalid arguments.")
        spec = PARAMETERS[command]
        require(args.keys() <= spec.keys(), "Unsupported argument.")
        if "expectedSha256" in args:
            require(args["expectedSha256"] == self.digest, "Snapshot hash mismatch.")
        if command == "summary":
            return dict(self.envelope(self.hashes), Total=len(self.rows), Pending=self.pending,
                        Counts=dict(self.counts), Stale=sum(r["Stale"] for r in self.rows),
                        Inherited=sum(r.get("Inherited", False) for r in self.rows))
        task = command == "tasks"
        limit = args.get("limit", MAX_TASKS if task else MAX_PAGE)
        offset = args.get("offset", 0)
        require(type(limit) is int and 1 <= limit <= (MAX_TASKS if task else MAX_PAGE), "Limit out of range.")
        require(type(offset) is int and 0 <= offset <= MAX_ROWS, "Offset out of range.")
        choice = args.get("status", "pending" if task else "all")
        if command == "locate":
            sheet, handle = args.get("sheet"), args.get("handle")
            require(type(sheet) is str and sheet in self.hashes, "Use a valid report sheet alias.")
            require(type(handle) is str and re.fullmatch("[1-9A-Fa-f][0-9A-Fa-f]{0,15}",handle),
                    "Supply one hexadecimal drawing handle.")
            handle = handle.upper()
        else:
            require(type(choice) is str and choice in spec["status"]["enum"], "Unsupported status.")
        selected, keys, total = [], set(), 0
        for i, r in enumerate(self.rows):
            if command == "locate":
                if not any(self.aliases[r[k + "Name"]] == sheet and r[k + "Handle"] == handle
                           for k in ("Plan", "Front")):
                    continue
            elif choice != "all" and not (choice == "pending" and r["Status"] != "current") and choice != r["Status"]:
                continue
            if offset <= total < offset + limit:
                selected.append(self.evidence(i, task))
                keys.update((self.aliases[r["PlanName"]], self.aliases[r["FrontName"]]))
            total += 1
        page = dict(self.envelope(keys or self.hashes), Total=total, Offset=offset,
                    NextOffset=offset + len(selected) if total > offset + len(selected) else None)
        if task:
            page.update(ConfirmInCad=True, RecheckBaseline=True, Tasks=selected)
        else:
            page["Rows"] = selected
        return page


# The RPC allowlist contains no path, query language, command or free-form prompt.
PIN = {"type": "string", "pattern": "^[0-9a-f]{64}$",
       "description": "Optional ReportSha256 from a prior summary. Reject a different snapshot."}
PAGING = {"limit": {"type": "integer", "minimum": 1, "maximum": MAX_PAGE},
          "offset": {"type": "integer", "minimum": 0, "maximum": MAX_ROWS}}
PARAMETERS = {
    "summary": {"expectedSha256": PIN},
    "list": {"expectedSha256": PIN, **PAGING,
             "status": {"type": "string", "enum": ["all", "pending"] + STATUS}},
    "locate": {"expectedSha256": PIN, **PAGING,
               "sheet": {"type": "string", "pattern": "^S[1-9][0-9]{0,2}$"},
               "handle": {"type": "string", "pattern": "^[1-9a-fA-F][0-9a-fA-F]{0,15}$"}},
    "tasks": {"expectedSha256": PIN, **PAGING,
              "limit": {"type": "integer", "minimum": 1, "maximum": MAX_TASKS},
              "status": {"type": "string", "enum": ["pending"] + sorted(ACTIONS)}},
}
DESCRIPTIONS = {
    "summary": "Count evidence in this saved report and list anonymous sheet aliases with SHA-256 values.",
    "list": "Filter saved window evidence. Pending includes all results except current. Offset starts at zero.",
    "locate": "Find a hexadecimal handle within a specific report sheet alias. No live CAD access.",
    "tasks": "Return limited read-only checks for a working copy. Recheck all baseline tokens in CAD; no write authority.",
}
PREFIX = "dwg_window_"
TOOLS = [{"name": PREFIX + key, "description": DESCRIPTIONS[key],
          "inputSchema": {"type": "object", "properties": properties, "additionalProperties": False,
                          "required": ["sheet", "handle"] if key == "locate" else []},
          "annotations": {"readOnlyHint": True, "destructiveHint": False,
                          "idempotentHint": True, "openWorldHint": False}}
         for key, properties in PARAMETERS.items()]


def error(code, message, request_id=None):
    response = {"jsonrpc": "2.0", "error": {"code": code, "message": message}}
    if request_id is not None:
        response["id"] = request_id
    return response


def tool_result(data=None, message=None):
    if message is not None:
        return {"isError": True, "content": [{"type": "text", "text": message}]}
    return {"isError": False, "content": [{"type": "text", "text": compact(data)}],
            "structuredContent": data}


class Session:
    """One local stdio session. It never initiates a request or opens a listener."""
    def __init__(self, snapshot):
        self.snapshot = snapshot
        self.stage = "new"
        self.ids = set()
        self.calls = deque()

    def respond(self, message):
        if (type(message) is dict and message.get("jsonrpc") == "2.0" and "method" not in message
                and "id" in message and ("error" in message or "result" in message)):
            return None  # This server never requests anything from clients.
        if type(message) is not dict or message.get("jsonrpc") != "2.0" or type(message.get("method")) is not str:
            return error(-32600, "Invalid Request")
        method, params = message["method"], message.get("params", {})
        ident = message.get("id")
        if "id" not in message:
            if (self.stage == "negotiated" and method == "notifications/initialized"
                    and type(params) is dict and params.keys() <= {"_meta"}
                    and type(params.get("_meta", {})) is dict):
                self.stage = "ready"
            return None
        if not ((type(ident) is str and len(ident) <= 256) or type(ident) is int):
            return error(-32600, "Invalid request id")
        if ident in self.ids or len(self.ids) >= 10_000:
            return error(-32600, "Request id reused or session exhausted", ident)
        self.ids.add(ident)
        if not message.keys() <= {"jsonrpc", "id", "method", "params"}:
            return error(-32600, "Invalid Request", ident)
        if type(params) is not dict or type(params.get("_meta", {})) is not dict:
            return error(-32602, "Invalid params", ident)
        params = {k: v for k, v in params.items() if k != "_meta"}
        invalid = error(-32602, "Invalid params", ident)
        if method == "initialize":
            client = params.get("clientInfo")
            if self.stage != "new":
                return error(-32600, "Already initialized", ident)
            if (set(params) != {"protocolVersion", "capabilities", "clientInfo"}
                    or type(params["protocolVersion"]) is not str or not params["protocolVersion"]
                    or type(params["capabilities"]) is not dict or type(client) is not dict
                    or not all(type(client.get(k)) is str and client[k] for k in ("name", "version"))):
                return invalid
            self.stage = "negotiated"
            result = {"protocolVersion": PROTOCOL, "capabilities": {"tools": {"listChanged": False}},
                      "serverInfo": {"name": "plotnib-window-review", "version": "0.1.0"}}
        elif method == "ping":
            if params:
                return invalid
            result = {}
        elif self.stage != "ready":
            return error(-32002, "Finish initialization before using tools", ident)
        elif method == "tools/list":
            if params:
                return invalid
            result = {"tools": TOOLS}
        elif method == "tools/call":
            if (not params.keys() <= {"name", "arguments"} or type(params.get("name")) is not str
                    or type(params.get("arguments", {})) is not dict):
                return invalid
            name = params["name"]
            if not name.startswith(PREFIX) or name[len(PREFIX):] not in PARAMETERS:
                return error(-32602, "Unknown tool", ident)
            now = time.monotonic()
            while self.calls and now - self.calls[0] >= 10:
                self.calls.popleft()
            if len(self.calls) >= 30:
                result = tool_result(message="Tool rate limit reached. Retry after ten seconds.")
            else:
                self.calls.append(now)
                try:
                    output = self.snapshot.query(name[len(PREFIX):], params.get("arguments", {}))
                    result = tool_result(output)
                except Invalid as exc:
                    result = tool_result(message=str(exc))
        else:
            return error(-32601, "Method not found", ident)
        return {"jsonrpc": "2.0", "id": ident, "result": result}


def serve(snapshot, source, destination):
    session = Session(snapshot)
    while True:
        raw = source.readline(MAX_LINE + 1)
        if not raw:
            return
        if len(raw) > MAX_LINE:
            while raw and not raw.endswith(b"\n"):
                raw = source.readline(MAX_LINE + 1)
            response = error(-32600, "Request exceeds 64 KiB")
        else:
            try:
                response = session.respond(parse(raw))
            except Invalid:
                response = error(-32700, "Parse error")
        if response is not None:
            destination.write(compact(response).encode("utf-8") + b"\n")
            destination.flush()


class Parser(argparse.ArgumentParser):
    def error(self, message):
        raise Invalid("Invalid arguments. See --help for available commands.")


def main(argv=None):
    parser = Parser(prog="bridge.py", description=__doc__, allow_abbrev=False)
    parser.add_argument("--report", action="append", required=True, help="One local DWGWINREVIEW or DWGWINCHECK report.")
    parser.add_argument("--expect-sha", action="append", help="Optional lowercase SHA-256 of that saved report.")
    options = parser.add_subparsers(dest="command", required=True, parser_class=Parser)
    for command, spec in PARAMETERS.items():
        sub = options.add_parser(command, help=DESCRIPTIONS[command], allow_abbrev=False)
        if "limit" in spec:
            sub.add_argument("--limit", type=int, default=argparse.SUPPRESS,
                             help=f"1 to {spec['limit']['maximum']}")
            sub.add_argument("--offset", type=int, default=0)
        if "status" in spec:
            sub.add_argument("--status", choices=spec["status"]["enum"], default=argparse.SUPPRESS)
        if command == "locate":
            sub.add_argument("--sheet", required=True, help="Use a sheet alias from summary, e.g. S1.")
            sub.add_argument("--handle", required=True)
    options.add_parser("mcp", help="Serve this snapshot via stdio until the parent closes stdin.")
    args = vars(parser.parse_args(argv))
    command = args.pop("command")
    paths = args.pop("report")
    pins = args.pop("expect_sha") or []
    require(len(paths) == 1, "Specify exactly one report.")
    require(len(pins) <= 1, "Specify at most one report hash.")
    snapshot = Snapshot(paths[0], pins[0] if pins else None)
    if command == "mcp":
        serve(snapshot, sys.stdin.buffer, sys.stdout.buffer)
    else:
        print(compact(snapshot.query(command, args)))
    return 0


if __name__ == "__main__":
    try:
        sys.exit(main())
    except Invalid as exc:
        print(str(exc), file=sys.stderr)
        sys.exit(2)
    except BrokenPipeError:
        sys.exit(0)
    except (OSError, OverflowError, UnicodeError, ValueError):
        print("Unable to open or process the selected local JSON report.", file=sys.stderr)
        sys.exit(2)
