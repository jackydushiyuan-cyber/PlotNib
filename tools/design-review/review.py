"""Check explicitly selected window widths against local spec-project/1 entries."""
from __future__ import annotations

import argparse
from collections import Counter
from copy import deepcopy
from decimal import Decimal
import hashlib
import importlib.util
from pathlib import Path
import re
import sys

# Reuse the exact single-snapshot validator. No user input controls this import.
sys.dont_write_bytecode = True
_SOURCE = Path(__file__).resolve().parents[1] / "window-review" / "bridge.py"
_MOD = importlib.util.spec_from_file_location("dwg_window_bridge", _SOURCE)
bridge = importlib.util.module_from_spec(_MOD)
_MOD.loader.exec_module(bridge)
require, fields, Invalid = bridge.require, bridge.fields, bridge.Invalid

RULE_KEY = "window_width_mm"
SCOPE = "plotnib/design-scope/1"
RESULT = "plotnib/design-review/1"
PROJECT = set("schema id rev variant name updated release baseline sources items targets conditions values notes".split())
SOURCE = set("id title code kind issuer url effective scope origin status level enabled entries file".split())
ENTRY = set("id ref text verified kind origin".split())
COURSE = {"课程文档", "课堂转写", "项目记录"}
ENGINEERING = {"国家规范", "国家标准", "行业标准", "地方文件"}
RESERVED = {"prototype", "constructor", "hasOwnProperty", "isPrototypeOf", "propertyIsEnumerable",
            "toLocaleString", "toString", "valueOf"}
MAX_WINDOWS = 500
MAX_TERMS = 32
MAX_CHECKS = 1024


def ident(value):
    require(type(value) is str and re.fullmatch("[A-Za-z][A-Za-z0-9_-]{0,79}", value)
            and value not in RESERVED, "Invalid workbench id.")
    return value


def level(value):
    require(type(value) is int and 1 <= value <= 5, "Invalid priority.")
    return value


def label(value, size):
    require(type(value) is str and value.strip() and len(value) <= size
            and not re.search(r"[\x00-\x08\x0b\x0c\x0e-\x1f\u202a-\u202e\u2066-\u2069\ud800-\udfff]", value),
            "Invalid workbench text.")


def validate_rule(rule):
    fields(rule, {"key", "label", "unit", "op", "value"}, {"mandatory"})
    ident(rule["key"])
    label(rule["label"], 72)
    bridge.clean(rule["unit"], 18)
    require(rule["op"] in ("eq", "min", "max") and type(rule.get("mandatory", False)) is bool)
    v = rule["value"]
    bridge.as_number(v, 1e9)
    require(Decimal(str(v)).normalize().as_tuple().exponent >= -6, "More than six decimal places.")


def project(doc, digest):
    """A narrow projection of Projects.solve. Never read template or project values as measurements."""
    fields(doc, PROJECT)
    require(doc["schema"] == "spec-project/1" and doc["variant"] in ("blank", "guide", "simple"),
            "Provide an exported spec-project/1 project.")
    require(doc["release"] == "" if doc["variant"] == "blank" else bridge.is_sha(doc["release"]))
    label(doc["name"], 80)
    label(doc["updated"], 40)
    require(all(type(doc[k]) is dict for k in ("items", "targets", "conditions", "values")))
    require(type(doc["notes"]) is list and len(doc["notes"]) <= 100)
    require(type(doc["baseline"]) is list and len(doc["baseline"]) <= 1000)
    require(type(doc["sources"]) is list and len(doc["sources"]) <= 500)
    baseline = dict(Project=ident(doc["id"]), Revision=ident(doc["rev"]), Variant=doc["variant"],
                    Release=doc["release"], ProjectSha256=digest)
    sources, entries, rules = set(), set(), {}
    characters = 0
    metric_label = None
    for s in doc["sources"]:
        fields(s, SOURCE - {"file"}, {"file"})
        sid = ident(s["id"])
        require(sid not in sources, "Duplicate source.")
        sources.add(sid)
        label(s["title"], 160)
        require(type(s["kind"]) is str and s["kind"] in COURSE | ENGINEERING | {"其他"})
        require(s["origin"] in ("builtin", "user", "shared", "ai"))
        require(s["status"] in ("verified", "pending") and type(s["enabled"]) is bool)
        require(type(s["entries"]) is list and len(s["entries"]) <= 18000)
        rank = level(s["level"])
        for e in s["entries"]:
            fields(e, ENTRY, {"page", "level", "rule", "url", "tags"})
            eid = ident(e["id"])
            require(eid not in entries and len(entries) < 36000, "Duplicate entry or too many entries.")
            entries.add(eid)
            label(e["ref"], 100)
            label(e["kind"], 32)
            label(e["text"], 12000)
            characters += len(e["text"])
            require(characters <= 12_000_000)
            require(type(e["verified"]) is bool and e["origin"] in ("user", "ai", "shared", "builtin", "file"))
            priority = level(e["level"]) if e.get("level") is not None else rank
            r = e.get("rule")
            if r is None:
                continue
            require(e["origin"] != "builtin", "Template excerpts are not executable rules.")
            validate_rule(r)
            if r["key"] != RULE_KEY:
                continue
            require(r["unit"] == "mm" and r["value"] > 0, "Window width requires positive millimetres.")
            require(metric_label is None or r["label"] == metric_label, "Inconsistent window width labels.")
            metric_label = r["label"]
            reasons = []
            if not s["enabled"]:
                reasons.append("source_disabled")
            if s["status"] != "verified":
                reasons.append("source_pending")
            if not e["verified"]:
                reasons.append("entry_pending")
            if s["kind"] == "其他":
                reasons.append("track_unspecified")
            rules[eid] = dict(Source=sid, Entry=eid, Priority=priority, Mandatory=r.get("mandatory", False),
                              Track="course" if s["kind"] in COURSE else "code",
                              Op=r["op"], Value=r["value"], Reasons=reasons)
    return baseline, rules


def bounds(term):
    return (term["Value"] if term["Op"] != "max" else None,
            term["Value"] if term["Op"] != "min" else None)


def disjoint(a, b):
    lo1, hi1 = bounds(a)
    lo2, hi2 = bounds(b)
    return (lo1 is not None and hi2 is not None and lo1 > hi2 or
            lo2 is not None and hi1 is not None and lo2 > hi1)


def suggest(terms, confirmed):
    """Priorities inform the draft only. Keep conflicting pairs for both tracks."""
    eligible = [r for r in terms if not r["Reasons"] and confirmed]
    accepted, conflicts, tied = [], [], False
    for rank in range(5, 0, -1):
        pool = []
        for r in eligible:
            if r["Priority"] != rank:
                continue
            blocked = [u for u in accepted if disjoint(u, r)]
            if blocked:
                conflicts.extend({"Higher": u["Entry"], "Lower": r["Entry"]} for u in blocked)
            else:
                pool.append(r)
        for i, a in enumerate(pool):
            for b in pool[i+1:]:
                if disjoint(a, b):
                    tied = True
                    conflicts.append({"Tie": [a["Entry"], b["Entry"]]})
        if tied:
            break
        accepted.extend(pool)
    valid = accepted and not tied
    return dict(Status="tie" if tied else "proposed" if valid else "pending",
                Min=max((bounds(x)[0] for x in accepted if x["Op"] != "max"), default=None) if valid else None,
                Max=min((bounds(x)[1] for x in accepted if x["Op"] != "min"), default=None) if valid else None,
                Accepted=[x["Entry"] for x in accepted], Conflicts=conflicts,
                Pending=[x["Entry"] for x in terms if x not in eligible])


def identity(snapshot, index):
    row = snapshot.rows[index]
    sides = {k: {"Sheet": snapshot.aliases[row[k + "Name"]], "Handle": row[k + "Handle"]}
             for k in ("Plan", "Front")}
    return dict(Row=index+1, Link=row["Link"], SourceHeadId=row.get("SourceHeadId"), **sides)


def evidence(row):
    reasons, widths = [], {}
    if row["Status"] != "current":
        reasons.append("window_" + row["Status"])
    if row["Stale"]:
        reasons.append("identity_stale")
    if any(m is not None and m["Divisions"] is None
           for m in (row["Plan"], row["Front"], row["OldPlan"], row["OldFront"])):
        reasons.append("divisions_unknown")
    for side in ("Plan", "Front"):
        m = row[side]
        if m is None:
            reasons.append("missing_" + side.lower())
        else:
            widths[side] = Decimal(str(m["Right"])) - Decimal(str(m["Left"]))
    return widths, reasons


def compare(term, widths):
    lo, hi = bounds(term)
    return all((lo is None or w >= Decimal(str(lo))) and (hi is None or w <= Decimal(str(hi)))
               for w in widths.values()) and len(widths) == 2


def track(rows):
    counts = Counter(x["Status"] for x in rows)
    status = "fail" if counts["fail"] else "pending" if counts["pending"] else "pass" if rows else "not_assessed"
    return dict(Status=status, Counts=dict(counts), Rows=rows)


class Assessment:
    def __init__(self, project_path, report_path):
        self.spec, self.rules = project(*bridge.read_once(project_path))
        self.snapshot = bridge.Snapshot(report_path)
        self.cad = self.snapshot.query("summary", {})["Baseline"]

    def inspect(self, offset=0):
        require(type(offset) is int and 0 <= offset <= bridge.MAX_ROWS)
        end = min(len(self.snapshot.rows), offset + bridge.MAX_PAGE)
        examples = [dict(identity(self.snapshot, i), Confirmed=False, Rules=[]) for i in range(offset, end)]
        observations = []
        for i in range(offset, end):
            row = self.snapshot.rows[i]
            widths, reasons = evidence(row)
            observations.append(dict(Row=i+1, Status=row["Status"], Reasons=reasons,
                                     Widths={k: float(v) for k, v in widths.items()}))
        rules = sorted(self.rules.values(), key=lambda t: (-t["Priority"], t["Entry"]))
        return dict(Format="plotnib/design-preview/1", ReadOnly=True, Metric=RULE_KEY, Unit="mm",
                    Template=dict(Format=SCOPE, Spec=deepcopy(self.spec), Cad=deepcopy(self.cad), Windows=examples),
                    Observations=observations, WindowCount=len(self.snapshot.rows),
                    NextOffset=end if end < len(self.snapshot.rows) else None,
                    RuleCount=len(rules), Rules=deepcopy(rules[:64]), OmittedRules=max(0, len(rules)-64),
                    WarningCount=self.snapshot.warning_count)

    def check(self, scope, scope_sha):
        fields(scope, {"Format", "Spec", "Cad", "Windows"})
        require(scope["Format"] == SCOPE and bridge.is_sha(scope_sha))
        rows = scope["Windows"]
        require(type(rows) is list and len(rows) <= MAX_WINDOWS, "Select at most 500 windows.")
        snap = self.snapshot
        issues = []
        if scope["Spec"] != self.spec:
            issues.append("spec_changed")
        if scope["Cad"] != self.cad:
            issues.append("cad_changed")
        result = dict(Format=RESULT, ReadOnly=True, Coverage="selected_window_width_rules_only",
                      Metric=RULE_KEY, Unit="mm", ScopeSha256=scope_sha, Spec=deepcopy(self.spec), Cad=deepcopy(self.cad),
                      WarningCount=snap.warning_count, WindowCount=len(snap.rows), PendingWindows=snap.pending,
                      Issues=issues, Design=[], Course=track([]), Code=track([]))
        if issues:
            result.update(State="stale", Selected=0)
            return result
        if not rows:
            issues.append("empty_selection")
        if snap.warning_count:
            issues.append("inspect_cad_warnings")
        outcomes = {"course": [], "code": []}
        seen, checks = set(), 0
        for item in rows:
            fields(item, {"Row", "Link", "SourceHeadId", "Plan", "Front", "Confirmed", "Rules"})
            num, confirmed = item["Row"], item["Confirmed"]
            require(type(num) is int and 1 <= num <= len(snap.rows) and num not in seen, "Invalid window selection.")
            seen.add(num)
            selected = identity(snap, num-1)
            require(all(item[k] == v for k, v in selected.items()), "Selected window identity differs.")
            require(type(confirmed) is bool)
            refs = item["Rules"]
            require(type(refs) is list and 0 < len(refs) <= MAX_TERMS, "Select 1 to 32 rules per window.")
            checks += len(refs)
            require(checks <= MAX_CHECKS, "Select at most 1024 window and rule combinations.")
            terms, used = [], set()
            for ref in refs:
                fields(ref, {"Source", "Entry"})
                eid = ident(ref["Entry"])
                require(eid not in used and eid in self.rules and self.rules[eid]["Source"] == ref["Source"],
                        "Unknown, repeated or unsupported window rule.")
                used.add(eid)
                terms.append(self.rules[eid])
            terms.sort(key=lambda t: (-t["Priority"], t["Entry"]))
            row = snap.rows[num-1]
            widths, reasons = evidence(row)
            if not confirmed:
                reasons.append("scope_unconfirmed")
            if snap.warning_count:
                reasons.append("inspect_cad_warnings")
            result["Design"].append(dict(selected, WindowStatus=row["Status"], Confirmed=confirmed,
                                         Widths={k: float(v) for k, v in widths.items()},
                                         Draft=suggest(terms, confirmed)))
            for t in terms:
                why = reasons + t["Reasons"]
                status = "pending" if why else "pass" if compare(t, widths) else "fail"
                if status == "fail":
                    why.append("outside_required_range")
                outcomes[t["Track"]].append(dict(t, Row=num, Status=status, Reasons=why))
        result.update(Selected=len(seen), Course=track(outcomes["course"]), Code=track(outcomes["code"]))
        states = [result[k]["Status"] for k in ("Course", "Code")]
        result["State"] = "fail" if "fail" in states else "pending" if issues or "pending" in states else "evaluated"
        return result


def main():
    parser = bridge.Parser(prog="review.py", description=__doc__, allow_abbrev=False)
    parser.add_argument("--project", required=True, action="append")
    parser.add_argument("--report", required=True, action="append")
    commands = parser.add_subparsers(dest="command", required=True, parser_class=bridge.Parser)
    view = commands.add_parser("inspect", help="Preview candidate scopes and explicit width rules.", allow_abbrev=False)
    view.add_argument("--offset", type=int, default=0)
    use = commands.add_parser("check", help="Assess the selected, pinned scope.", allow_abbrev=False)
    use.add_argument("--scope", required=True, action="append")
    args = parser.parse_args()
    require(len(args.project) == len(args.report) == 1 and (args.command != "check" or len(args.scope) == 1),
            "Specify each file only once.")
    audit = Assessment(args.project[0], args.report[0])
    result = audit.inspect(args.offset) if args.command == "inspect" else audit.check(*bridge.read_once(args.scope[0]))
    print(bridge.compact(result))
    return {"stale": 3, "fail": 4, "pending": 5}.get(result.get("State"), 0)


if __name__ == "__main__":
    try:
        sys.exit(main())
    except Invalid as exc:
        print(str(exc), file=sys.stderr)
        sys.exit(2)
    except BrokenPipeError:
        sys.exit(0)
    except (OSError, UnicodeError, ValueError, OverflowError):
        print("Unable to read the selected inputs.", file=sys.stderr)
        sys.exit(2)
