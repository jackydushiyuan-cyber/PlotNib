"""Read-only office draft CLI. Only the explicitly selected local JSON files are read."""
from __future__ import annotations

import importlib.util
import os
from pathlib import Path
import re
import stat
import sys

# Imports are fixed relative to this script, never taken from a project or CLI option.
sys.dont_write_bytecode = True
_MODULE = importlib.util.spec_from_file_location(
    "office_design_review", Path(__file__).resolve().parents[1] / "design-review" / "review.py")
review = importlib.util.module_from_spec(_MODULE)
_MODULE.loader.exec_module(review)
bridge, Invalid, require = review.bridge, review.Invalid, review.require

FORMAT = "plotnib/office-brief/1"
DOMAIN = dict(windowWidth=list(range(1500, 2101, 100)), floorHeight=[3360, 3600, 3840],
              lobbySetback=list(range(900, 1801, 100)))
MAX_BYTES, PAGE = 32768, 64
EXPECTED = {"format", *DOMAIN, "sourceSha256", "entries"}
HELP = {
    "format": "plotnib/office-help/1",
    "commands": [
        "choices [--project FILE.json] [--offset N]",
        "preview --project FILE.json --entry ID [--entry ID ...] [--expect-sha256 SHA]",
        "make --width MM --height MM --setback MM [--project FILE.json --entry ID ... --expect-sha256 SHA]",
        "check --brief FILE.json|- [--project FILE.json]",
    ],
    "notes": ["Explicit draft choices only. No CAD access or compliance assessment.",
              "Use the sourceSha256 from choices to pin the project before preview and make.",
              "Only a successful make emits office-brief/1. Check the exit code before saving."],
    "exit": {"0": "ok", "2": "invalid_input", "5": "pending"},
}
REASONS = {"invalid_domain", "duplicate_or_invalid_entry", "unknown_or_unverified_selection",
           "project_and_entries_required_together", "invalid_source_digest"}


def summary(kind, state, **extra):
    return dict(format="plotnib/office-" + kind + "/1", state=state, readOnly=True,
                scope="draft_window_width_only", engineeringAssessment="not_assessed",
                courseAssessment="not_assessed",
                risks=["no_cad_measurements", "verify_source_and_applicability"], **extra)


def selection(entries):
    try:
        require(type(entries) is list and len(entries) <= review.MAX_TERMS)
        require(len({review.ident(e) for e in entries}) == len(entries))
    except Invalid:
        raise Invalid("duplicate_or_invalid_entry") from None


def validate(obj):
    bridge.fields(obj, EXPECTED)
    require(obj["format"] == FORMAT)
    for key, allowed in DOMAIN.items():
        require(type(obj[key]) is int and obj[key] in allowed, "invalid_domain")
    selection(obj["entries"])
    sha = obj["sourceSha256"]
    require(not obj["entries"] if sha is None else bridge.is_sha(sha), "invalid_source_digest")
    return obj


def parse_brief(raw):
    require(0 < len(raw) <= MAX_BYTES)
    return validate(bridge.parse(raw.removeprefix(b"\xef\xbb\xbf")))


def brief_file(name):
    """Same local-file policy as the bridge, with a much smaller limit and optional UTF-8 BOM."""
    if name == "-":
        return parse_brief(sys.stdin.buffer.read(MAX_BYTES + 1))
    p = Path(name)
    require(name and not name.startswith(("\\", "//")) and p.suffix.lower() == ".json"
            and ".." not in p.parts and not (p.drive and not p.is_absolute()))
    p = p.absolute()
    if os.name == "nt":
        import ctypes
        require(re.fullmatch("[A-Za-z]:", p.drive) and
                ctypes.windll.kernel32.GetDriveTypeW(p.anchor) in (2, 3, 5, 6))
        require(all(":" not in s and not bridge.DEVICE.match(s) for s in p.parts[1:]))
    current = Path(p.anchor)
    for part in p.parts[1:]:
        current /= part
        prior = current.lstat()
        require(not stat.S_ISLNK(prior.st_mode) and
                not getattr(prior, "st_file_attributes", 0) & getattr(stat, "FILE_ATTRIBUTE_REPARSE_POINT", 0x400))
    require(stat.S_ISREG(prior.st_mode) and 0 < prior.st_size <= MAX_BYTES)
    flags = os.O_RDONLY | getattr(os, "O_BINARY", 0) | getattr(os, "O_NOFOLLOW", 0) | getattr(os, "O_NONBLOCK", 0)
    with os.fdopen(os.open(p, flags), "rb") as f:
        opened = os.fstat(f.fileno())
        require(stat.S_ISREG(opened.st_mode) and os.path.samestat(prior, opened))
        raw = f.read(MAX_BYTES + 1)
        after = os.fstat(f.fileno())
    require(len(raw) == prior.st_size == after.st_size and prior.st_mtime_ns == after.st_mtime_ns)
    return parse_brief(raw)


def term_info(rule):
    return dict(source=rule["Source"], entry=rule["Entry"], priority=rule["Priority"],
                track=rule["Track"], mandatory=rule["Mandatory"], op=rule["Op"], value=rule["Value"])


def rank(rule):
    return -rule["Priority"], rule["Entry"]


def choices(path, offset):
    sha, rules = None, {}
    if path is not None:
        spec, rules = review.project(*bridge.read_once(path))
        sha = spec["ProjectSha256"]
    eligible = sorted((r for r in rules.values() if not r["Reasons"]), key=rank)
    require(0 <= offset <= len(eligible))
    end = offset + PAGE
    count = 1
    for values in DOMAIN.values():
        count *= len(values)
    return summary("choices", "choices", unit="mm", domain=DOMAIN, combinations=count,
                   sourceSha256=sha, metric=review.RULE_KEY, eligibleCount=len(eligible),
                   excludedCount=len(rules)-len(eligible), nextOffset=end if end < len(eligible) else None,
                   entries=[term_info(r) for r in eligible[offset:end]])


def evaluate(sha, rules, entries):
    selection(entries)
    require(entries and all(e in rules and not rules[e]["Reasons"] for e in entries),
            "unknown_or_unverified_selection")
    terms = sorted((rules[e] for e in entries), key=rank)
    proposal = review.suggest(terms, True)
    allowed = [w for w in DOMAIN["windowWidth"] if proposal["Status"] == "proposed"
               and (proposal["Min"] is None or w >= proposal["Min"])
               and (proposal["Max"] is None or w <= proposal["Max"])]
    issues = []
    if proposal["Status"] == "tie":
        issues.append("same_priority_conflict")
    elif not allowed:
        issues.append("no_available_width")
    if any("Higher" in c for c in proposal["Conflicts"]):
        issues.append("lower_priority_conflict")
    return dict(sourceSha256=sha, selected=[term_info(t) for t in terms], accepted=proposal["Accepted"],
                allowed=allowed, conflicts=proposal["Conflicts"], issues=issues)


def preview(path, entries, expected=None):
    doc, sha = bridge.read_once(path)
    if expected is not None and sha != expected:
        return summary("preview", "pending", issues=["source_changed"], sourceSha256=sha, allowed=[])
    _, rules = review.project(doc, sha)
    data = evaluate(sha, rules, entries)
    return summary("preview", "proposed" if data["allowed"] else "pending", **data)


def make(width, height, setback, path, entries, expected):
    # Only emit the six fields the CAD importer accepts. No evidence is inferred from those fields.
    obj = dict(format=FORMAT, windowWidth=width, floorHeight=height, lobbySetback=setback,
               sourceSha256=None, entries=[])
    validate(obj)
    require((path is not None) == bool(entries) and (path is not None or expected is None),
            "project_and_entries_required_together")
    if path is not None:
        plan = preview(path, entries, expected)
        if width not in plan["allowed"]:
            plan["state"] = "pending"
            if plan["allowed"]:
                plan["issues"].append("selected_width_outside_draft")
            return plan
        obj.update(sourceSha256=plan["sourceSha256"], entries=entries)
    return validate(obj)


def check(obj, path):
    sha, entries, width = obj["sourceSha256"], obj["entries"], obj["windowWidth"]
    dimensions = {k: obj[k] for k in DOMAIN}

    def pending(issue):
        return summary("check", "pending", sourceSha256=sha, issues=[issue], allowed=[])

    if sha is None:
        if path is not None:
            return pending("source_not_pinned")
        return summary("check", "manual", sourceSha256=None, issues=["no_selected_rules"], allowed=[], **dimensions)
    if path is None:
        return pending("project_required")
    try:
        doc, actual = bridge.read_once(path)
        if sha != actual:
            return pending("source_changed")
        _, rules = review.project(doc, actual)
    except (OSError, ValueError, OverflowError):
        return pending("project_unavailable_or_invalid")
    if not entries:
        return pending("no_selected_rules")
    if not all(e in rules and not rules[e]["Reasons"] for e in entries):
        return pending("unknown_or_unverified_selection")
    data = evaluate(sha, rules, entries)
    # Compare only the proposed parameter, never manufacture two CAD measurements.
    unmet = {"course": [], "engineering": []}
    for eid in entries:
        t = rules[eid]
        lo, hi = review.bounds(t)
        if (lo is not None and width < lo) or (hi is not None and width > hi):
            unmet["course" if t["Track"] == "course" else "engineering"].append(eid)
    if width not in data["allowed"]:
        data["issues"].append("selected_width_outside_draft")
    if any(unmet.values()):
        data["issues"].append("unmet_selected_conditions")
    return summary("check", "pending" if data["issues"] else "draft", unmet=unmet, **dimensions, **data)


def integer(text):
    require(re.fullmatch(r"(?:0|[1-9][0-9]{0,4})", text))
    return int(text)


def dispatch(argv):
    commands = ("choices", "preview", "make", "check")
    if argv in (["-h"], ["--help"]) or len(argv) == 2 and argv[0] in commands and argv[1] in ("-h", "--help"):
        return HELP
    parser = bridge.Parser(prog="brief.py", add_help=False, allow_abbrev=False)
    sub = parser.add_subparsers(dest="command", required=True, parser_class=bridge.Parser)
    for name in commands:
        cmd = sub.add_parser(name, add_help=False, allow_abbrev=False)
        cmd.add_argument("--project", action="append", required=name == "preview")
        if name == "choices":
            cmd.add_argument("--offset", type=integer, action="append")
        if name in ("preview", "make"):
            cmd.add_argument("--entry", action="append", required=name == "preview")
            cmd.add_argument("--expect-sha256", action="append")
        if name == "make":
            for key in ("width", "height", "setback"):
                cmd.add_argument("--" + key, type=integer, action="append", required=True)
        if name == "check":
            cmd.add_argument("--brief", action="append", required=True)
    args = parser.parse_args(argv)

    def once(key, fallback=None):
        values = getattr(args, key)
        if values is None:
            return fallback
        require(len(values) == 1)
        return values[0]

    path = once("project")
    if args.command == "choices":
        return choices(path, once("offset", 0))
    if args.command == "check":
        return check(brief_file(once("brief")), path)
    expected = once("expect_sha256")
    require(expected is None or bridge.is_sha(expected), "invalid_source_digest")
    entries = args.entry or []
    selection(entries)
    if args.command == "preview":
        return preview(path, entries, expected)
    return make(once("width"), once("height"), once("setback"), path, entries, expected)


def main(argv):
    try:
        obj = dispatch(argv)
        code = 5 if obj.get("state") == "pending" else 0
    except (OSError, ValueError, OverflowError) as exc:
        # Avoid echoing paths, raw input, project text or local exception messages.
        reason = str(exc) if isinstance(exc, Invalid) and str(exc) in REASONS else "invalid_arguments_or_input"
        obj = dict(format="plotnib/office-error/1", state="invalid",
                   error=reason, hint="brief.py --help")
        code = 2
    # Deliberately emit one ASCII-safe UTF-8 JSON line, independent of the shell code page.
    sys.stdout.buffer.write(bridge.compact(obj).encode("ascii") + b"\n")
    return code


if __name__ == "__main__":
    try:
        sys.exit(main(sys.argv[1:]))
    except BrokenPipeError:
        sys.exit(0)
