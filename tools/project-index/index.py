"""Snapshot-only project queries. No SQL argument, executable path, DWG or input DB."""
import argparse
import ctypes
import datetime
import hashlib
import json
import os
from pathlib import Path
import re
import sqlite3
import stat
import sys
import tempfile

MIB = 1024 * 1024
FORMAT = "plotnib/project-index/1"
SCHEMA = (
    "CREATE TABLE Baseline(ManifestSha256,Series,ProjectId,LinkHead,Origin,SeedId,SourceSeries,SourceHeadId,Historical,Skipped)",
    "CREATE TABLE Sheets(Sheet TEXT PRIMARY KEY,Name,RecordedId,Sha,Status)",
    "CREATE TABLE Projects(Number INTEGER PRIMARY KEY,Id TEXT UNIQUE,Parent,Time,Action,Restored)",
    "CREATE TABLE Refs(Project INTEGER,Sheet TEXT,Version,Id,Sha,PRIMARY KEY(Project,Sheet))",
    "CREATE TABLE Events(Id TEXT PRIMARY KEY,Number,Series,ProjectId,Action,Time,Target,PlanSheet,PlanHandle,PlanSha,FrontSheet,FrontHandle,FrontSha,Inherited,Status)",
    "CREATE INDEX PlanLookup ON Events(PlanSheet,PlanHandle)",
    "CREATE INDEX FrontLookup ON Events(FrontSheet,FrontHandle)",
)


class Rejected(ValueError):
    """Safe, fixed diagnostics only."""


def require(condition, message="invalid project-index manifest"):
    if not condition:
        raise Rejected(message)


def sha(b):
    return hashlib.sha256(b).hexdigest()


def digest(s, size=64):
    return isinstance(s, str) and len(s) == size and re.fullmatch("[a-f0-9]+", s)


def unique(pairs):
    obj = dict(pairs)
    require(len(obj) == len(pairs))
    return obj


def fields(obj, keys):
    require(type(obj) is dict and set(obj) == set(keys.split()))


def number(n):
    return type(n) is int and 0 < n < 100000000


def timestamp(s):
    require(re.fullmatch(r"[0-9]{4}-[0-9]{2}-[0-9]{2}T[0-9]{2}:[0-9]{2}:[0-9]{2}\.[0-9]{7}Z", s))
    datetime.datetime.fromisoformat(s)


def populate(db, data, pin):
    fields(data, "Format Series ProjectId LinkHead Origin SeedId SourceSeries SourceHeadId Historical Skipped Sheets Projects Events")
    require(data["Format"] == FORMAT and digest(data["Series"], 32))
    require(data["Origin"] is None or digest(data["Origin"]))
    require(type(data["Historical"]) is bool and type(data["Skipped"]) is int and 0 <= data["Skipped"] < 100000000)
    if data["SeedId"] is None:
        require(data["SourceSeries"] is None and data["SourceHeadId"] is None)
    else:
        require(data["Origin"] and digest(data["SeedId"]) and digest(data["SourceSeries"], 32))
        require(data["Series"] != data["SourceSeries"] and (data["SourceHeadId"] == "" or digest(data["SourceHeadId"])))
    if data["Historical"]:
        require(data["SeedId"] and data["SourceHeadId"] == "")
    require(not data["Skipped"] or data["SourceHeadId"])
    sheets, projects, events = data["Sheets"], data["Projects"], data["Events"]
    require(all(type(a) is list for a in (sheets, projects, events)))
    require(1 <= len(sheets) <= 500 and 1 <= len(projects)*len(sheets) <= 120000 and len(events) <= 50000)
    db.execute("INSERT INTO Baseline VALUES (?,?,?,?,?,?,?,?,?,?)",
               (pin, *(data[k] for k in "Series ProjectId LinkHead Origin SeedId SourceSeries SourceHeadId Historical Skipped".split())))
    members, names = {}, set()
    for i, s in enumerate(sheets, 1):
        fields(s, "Sheet Name RecordedId Sha Status")
        require(s["Sheet"] == f"S{i}" and digest(s["RecordedId"]) and digest(s["Sha"]))
        require(re.fullmatch(r'[^\\/:?*"<>\x00-\x1f\x7f-\x9f|]{1,176}\.[dD][wW][gG]', s["Name"]))
        require(s["Name"].upper() not in names)
        names.add(s["Name"].upper())
        members[s["Sheet"]] = s
        db.execute("INSERT INTO Sheets VALUES (:Sheet,:Name,:RecordedId,:Sha,:Status)", s)
    previous, refs, sequence = "", {}, {}
    for i, p in enumerate(projects, 1):
        fields(p, "Number Id Parent Time Action Restored Sheets")
        require(number(p["Number"]) and p["Number"] == i and p["Parent"] == previous and digest(p["Id"]))
        require(p["Action"] in ("建立项目", "独立工作副本", "提交", "节点", "回退"))
        require(p["Restored"] in refs if p["Action"] == "回退" else p["Restored"] is None)
        timestamp(p["Time"])
        db.execute("INSERT INTO Projects VALUES (:Number,:Id,:Parent,:Time,:Action,:Restored)", p)
        previous = p["Id"]
        sequence[previous] = i
        versions = refs[previous] = {}
        require(isinstance(p["Sheets"], list) and len(p["Sheets"]) == len(sheets))
        for r in p["Sheets"]:
            fields(r, "Sheet Version Id Sha")
            require(r["Sheet"] in members and number(r["Version"]) and digest(r["Id"]) and digest(r["Sha"]))
            versions[r["Sheet"]] = r
            db.execute("INSERT INTO Refs VALUES (?,?,?,?,?)", (i, r["Sheet"], r["Version"], r["Id"], r["Sha"]))
    require(previous == data["ProjectId"])
    for key, s in members.items():
        same = s["RecordedId"] == versions[key]["Id"]
        require(not same or s["Sha"] == versions[key]["Sha"])
        require(s["Status"] in ("paused", "committed" if same else "uncommitted"))
    active, ends = {}, set()
    local, inherited, last_node, head = 0, 0, 0, ""
    for e in events:
        fields(e, "Id Number Series ProjectId Action Time Target PlanSheet PlanHandle PlanSha FrontSheet FrontHandle FrontSha Inherited Current")
        require(number(e["Number"]) and digest(e["Id"]) and digest(e["ProjectId"]) and type(e["Inherited"]) is bool)
        timestamp(e["Time"])
        a, b = e["PlanSheet"], e["FrontSheet"]
        require(a in members and b in members and a != b)
        require(all(re.fullmatch("[1-9A-F][0-9A-F]{0,15}", e[k]) for k in ("PlanHandle", "FrontHandle")))
        keys = {(a, b, e["PlanHandle"]), (b, a, e["FrontHandle"])}
        if e["Inherited"]:
            require(not local and data["SourceHeadId"] and e["Series"] == data["SourceSeries"])
            require(e["Number"] > inherited and e["Action"] in ("确认", "重新确认"))
            require(e["Action"] == "确认" or e["Number"] > 1)
            inherited, at = e["Number"], refs[projects[0]["Id"]]
        else:
            require(e["Series"] == data["Series"] and e["Number"] == local + 1 and sequence[e["ProjectId"]] >= last_node)
            local, head, last_node = e["Number"], e["Id"], sequence[e["ProjectId"]]
            at = refs[e["ProjectId"]]
        if e["Action"] in ("确认", "重新确认"):
            if e["Action"] == "重新确认":
                require(digest(e["Target"]) and e["Target"] != e["Id"])
                if not e["Inherited"]:  # An inherited target can remain solely in the owner's ledger.
                    old = active.pop(e["Target"])
                    require(old["Current"] is None and old["PlanSheet"] == a and old["FrontSheet"] == b)
                    ends.remove((a, b, old["PlanHandle"]))
                    ends.remove((b, a, old["FrontHandle"]))
                    db.execute("UPDATE Events SET Status='superseded' WHERE Id=?", (e["Target"],))
            else:
                require(e["Target"] is None)
            require(keys.isdisjoint(ends))
            require(e["PlanSha"] == at[a]["Sha"] and e["FrontSha"] == at[b]["Sha"])
            ends.update(keys)
            active[e["Id"]] = e
            status = "revoked" if e["Current"] is None else ("current" if e["Current"] else "stale")
        else:
            original = active.pop(e["Target"])
            require(e["Current"] is None and original["Current"] is None)
            require(e["Action"] == ("撤销继承" if original["Inherited"] else "撤销"))
            require(all(e[k] == original[k] for k in ("PlanSheet", "PlanHandle", "PlanSha", "FrontSheet", "FrontHandle", "FrontSha")))
            ends.difference_update(keys)
            status = "revocation"
        db.execute("INSERT INTO Events VALUES (:Id,:Number,:Series,:ProjectId,:Action,:Time,:Target,:PlanSheet,:PlanHandle,"
                   ":PlanSha,:FrontSheet,:FrontHandle,:FrontSha,:Inherited,:Status)", dict(e, Status=status))
    require(head == data["LinkHead"])
    for e in active.values():
        current = all(members[e[t+"Sheet"]]["Status"] == "committed" and versions[e[t+"Sheet"]]["Sha"] == e[t+"Sha"]
                      for t in ("Plan", "Front"))
        require(e["Current"] is current)


def regular(info):
    return not (info.st_file_attributes & stat.FILE_ATTRIBUTE_REPARSE_POINT)


def cache_file(key, create=False):
    require(digest(key), "expected a cache ID from rebuild")
    require(os.name == "nt", "this local-cache preview requires Windows")
    base = Path(os.environ["LOCALAPPDATA"])
    require(re.fullmatch(r"[a-zA-Z]:\\", base.anchor) and ".." not in base.parts and
            ctypes.windll.kernel32.GetDriveTypeW(base.anchor) == 3, "local fixed volume required")
    directory = base / "PlotNib" / "project-index-v1"
    for path in [*reversed(directory.parents), directory]:
        if create and path in (directory.parent, directory):
            try:
                path.mkdir()
            except FileExistsError:
                pass
        info = path.lstat()
        require(regular(info) and stat.S_ISDIR(info.st_mode), "unsafe cache directory")
    return directory / (key + ".sqlite3")


def read_cache(key):
    path = cache_file(key)
    s = path.lstat()
    require(regular(s) and stat.S_ISREG(s.st_mode) and s.st_nlink == 1 and 0 < s.st_size <= 128*MIB, "unsafe cache file")
    with path.open("rb") as source:
        blob = source.read(s.st_size+1)
    require(len(blob) == s.st_size and sha(blob) == key, "cache damaged; remove it and rebuild")
    return blob


def rebuild(db, expected):
    raw = sys.stdin.buffer.read(64*MIB+3)
    require(len(raw) <= 64*MIB+2, "oversized input")
    raw = raw.rstrip(b"\r\n")
    require(0 < len(raw) <= 64*MIB, "missing or oversized input")
    pin = sha(raw)
    require(expected is None or pin == expected, "manifest changed")
    obj = json.loads(raw.decode("ascii"), object_pairs_hook=unique)
    for ddl in SCHEMA:
        db.execute(ddl)
    populate(db, obj, pin)
    db.commit()
    blob = db.serialize()
    require(len(blob) <= 128*MIB, "index too large")
    key = sha(blob)
    path = cache_file(key, True)
    try:
        path.lstat()
    except FileNotFoundError:
        with tempfile.NamedTemporaryFile(dir=path.parent, delete=False, suffix=".partial") as target:
            target.write(blob)
            target.flush()
            os.fsync(target.fileno())
        try:
            # Windows rename is atomic and never replaces an existing target.
            os.rename(target.name, path)
        except FileExistsError:
            os.unlink(target.name)
    require(read_cache(key) == blob)
    return key


def project(n):
    require(n and re.fullmatch("p?[0-9]{1,8}", n) and int(n.lstrip("p")), "expected project number e.g. p0001")
    return int(n.lstrip("p"))


def select(db, a, key):
    base = dict(db.execute("SELECT * FROM Baseline").fetchone())
    require(a.expect_sha is None or base["ManifestSha256"] == a.expect_sha, "manifest changed")
    result = {"CacheId": key, "SnapshotOnly": True, "Baseline": base}
    if a.command in ("rebuild", "summary"):
        result["Counts"] = dict(db.execute(
            "SELECT (SELECT count(*) FROM Projects) AS Projects, count(*) AS Sheets,"
            "sum(s.RecordedId <> r.Id) AS Uncommitted, sum(s.Status='paused') AS Paused "
            "FROM Sheets s JOIN Refs r USING(Sheet) WHERE r.Project=(SELECT max(Number) FROM Projects)").fetchone())
        result["Events"] = dict(db.execute("SELECT Status,count(*) FROM Events GROUP BY Status"))
        return result
    require(1 <= a.limit <= 20 and 0 <= a.offset <= 120000, "invalid page")
    last = db.execute("SELECT max(Number) FROM Projects").fetchone()[0]
    args = []
    if a.command == "versions":
        sql = "SELECT * FROM Projects ORDER BY Number DESC"
    elif a.command == "sheets":
        n = project(a.project) if a.project else last
        require(n <= last, "unknown project")
        sql = ("SELECT r.*" + (",s.Name" if a.names else "") +
               (",s.RecordedId,s.Sha AS RecordedSha,s.Status" if n == last else "") +
               " FROM Refs r JOIN Sheets s USING(Sheet) WHERE Project=? ORDER BY s.rowid")
        args = [n]
    elif a.command == "diff":
        args = [project(a.before), project(a.after)]
        require(max(args) <= last, "unknown project")
        sql = ("SELECT a.Sheet,a.Version AS BeforeVersion,b.Version AS AfterVersion,a.Sha AS BeforeSha,b.Sha AS AfterSha,"
               "CASE WHEN a.Sha=b.Sha THEN 'record' ELSE 'content' END AS Kind "
               "FROM Refs a JOIN Refs b USING(Sheet) WHERE a.Project=? AND b.Project=? AND a.Id<>b.Id ORDER BY a.rowid")
    else:
        filters = ["1"]
        if a.status:
            filters.append("Status=?")
            args.append(a.status)
        if a.inherited:
            filters.append("Inherited=1")
        if a.sheet:
            require(db.execute("SELECT 1 FROM Sheets WHERE Sheet=?", (a.sheet,)).fetchone(), "unknown sheet")
            filters.append("(PlanSheet=? OR FrontSheet=?)")
            args += [a.sheet, a.sheet]
        if a.handle is not None:
            require(a.sheet and re.fullmatch("[1-9A-Fa-f][0-9A-Fa-f]{0,15}", a.handle), "require sheet and valid handle")
            filters.append("((PlanSheet=? AND PlanHandle=?) OR (FrontSheet=? AND FrontHandle=?))")
            args += [a.sheet, a.handle.upper()] * 2
        sql = "SELECT * FROM Events WHERE " + " AND ".join(filters) + " ORDER BY rowid DESC"
    rows = [dict(row) for row in db.execute(sql+" LIMIT ? OFFSET ?", (*args, a.limit+1, a.offset))]
    result.update(Rows=rows[:a.limit], NextOffset=a.offset+a.limit if len(rows)>a.limit else None)
    return result


def main():
    parser = argparse.ArgumentParser(description=__doc__, allow_abbrev=False)
    parser.add_argument("--cache", help="64 hex characters from rebuild")
    parser.add_argument("--expect-sha", help="pin the ASCII manifest SHA-256")
    commands = parser.add_subparsers(required=True, dest="command")
    commands.add_parser("rebuild", help="read one verified C# snapshot from stdin")
    commands.add_parser("summary")
    for verb in ("versions", "sheets", "diff", "links"):
        sub = commands.add_parser(verb, allow_abbrev=False)
        sub.add_argument("--limit", type=int, default=8)
        sub.add_argument("--offset", type=int, default=0)
        if verb == "sheets":
            sub.add_argument("--project")
            sub.add_argument("--names", action="store_true")
        elif verb == "diff":
            sub.add_argument("--before", required=True)
            sub.add_argument("--after", required=True)
        elif verb == "links":
            sub.add_argument("--status", choices=("current", "stale", "revoked", "revocation", "superseded"))
            sub.add_argument("--inherited", action="store_true")
            sub.add_argument("--sheet")
            sub.add_argument("--handle")
    a = parser.parse_args()
    require((a.cache is None) == (a.command == "rebuild"), "use a cache ID for queries only")
    require(hasattr(sqlite3.Connection, "deserialize") and hasattr(sqlite3.Connection, "serialize"), "Python 3.11+ with SQLite serialization required")
    db = sqlite3.connect(":memory:")
    try:
        db.execute("PRAGMA temp_store=MEMORY")
        db.execute("PRAGMA trusted_schema=OFF")
        db.row_factory = sqlite3.Row
        key = a.cache
        if key is None:
            key = rebuild(db, a.expect_sha)
        else:
            db.deserialize(read_cache(key))
        db.execute("PRAGMA trusted_schema=OFF")
        db.execute("PRAGMA query_only=ON")
        db.setlimit(sqlite3.SQLITE_LIMIT_LENGTH, MIB)
        db.set_authorizer(lambda code, arg, fn, *_: sqlite3.SQLITE_OK if
                          code in (sqlite3.SQLITE_READ, sqlite3.SQLITE_SELECT) or
                          code == sqlite3.SQLITE_FUNCTION and fn in {"count", "sum", "max"} else sqlite3.SQLITE_DENY)
        require(tuple(x[0] for x in db.execute("SELECT sql FROM sqlite_schema WHERE sql IS NOT NULL ORDER BY rowid")) == SCHEMA,
                "unexpected cache schema")
        print(json.dumps(select(db, a, key), ensure_ascii=True, separators=(",", ":")))
    finally:
        db.close()


if __name__ == "__main__":
    try:
        main()
    except (OSError, KeyError, TypeError, ValueError, sqlite3.Error, RecursionError, OverflowError) as exc:
        # Never echo filenames, manifest text or unexpected data in diagnostics.
        print(str(exc) if isinstance(exc, Rejected) else "Invalid snapshot, cache or local environment. Rebuild from a checked project.", file=sys.stderr)
        sys.exit(2)
