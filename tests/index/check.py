"""Use run.ps1 to compile the real exporter and generate isolated storage fixtures."""
from hashlib import sha256
from concurrent.futures import ThreadPoolExecutor
import json
import os
from pathlib import Path
import re
import shutil
import sqlite3
import subprocess
import sys

root = Path(sys.argv[1]).resolve(strict=True)
assert re.fullmatch("dwg-index-[a-f0-9]{12}", root.name) and (root/"Fixture.exe").is_file()
owner = root / "Owner"
exporter = root / "ProjectIndexExport.exe"
tool = Path(__file__).resolve().parents[2] / "tools" / "project-index" / "index.py"
app = root / "LocalAppData"
app.mkdir()
cache = app / "PlotNib" / "project-index-v1"
cli = [sys.executable, "-I", "-B", "-X", "utf8", tool]
count = 0


def check(ok, title):
    global count
    if not ok:
        raise AssertionError(title)
    count += 1
    print("OK", title)


def invoke(cmd, payload=b"", accepted=True, home=app):
    r = subprocess.run(cmd, input=payload, capture_output=True, timeout=25,
                       env=dict(os.environ, LOCALAPPDATA=str(home)))
    if accepted:
        if r.returncode:
            raise AssertionError((r.returncode, r.stderr))
        return r.stdout
    return r.returncode == 2 and not r.stdout and b"Traceback" not in r.stderr


def scan():
    return {p: (p.stat().st_mtime_ns, sha256(p.read_bytes()).digest()) for p in owner.rglob("*") if p.is_file()}


def build(data):
    return json.loads(invoke([*cli, "rebuild"], data))


def read(bundle, *args):
    return json.loads(invoke([*cli, "--cache", bundle["CacheId"], "--expect-sha",
                              bundle["Baseline"]["ManifestSha256"], *args]))


before = scan()
raw = invoke([exporter, owner])
check(b"private-" not in raw and b"Owner" not in raw and raw.isascii(), "no remarks, private context or paths in transport")
info = build(raw)
key = info["CacheId"]
check(info["Counts"] == dict(Projects=3, Sheets=2, Uncommitted=0, Paused=0), "checkpoint summary after restore")
check(info["Events"] == dict(superseded=1, current=1, revoked=1, revocation=1), "reconfirmation and revocation remain distinguishable")
check(read(info, "summary") == info and info["SnapshotOnly"], "restart reopens the pinned snapshot")
start = read(info, "versions", "--limit", "1")
next_page = read(info, "versions", "--offset", str(start["NextOffset"]))
check(start["Rows"][0]["Restored"] == next_page["Rows"][-1]["Id"] and next_page["NextOffset"] is None, "pagination and restore provenance")
check([r["Kind"] for r in read(info, "diff", "--before", "p0001", "--after", "2")["Rows"]] == ["content", "record"],
      "changed bytes versus different record for identical bytes")
check("Name" not in read(info, "sheets")["Rows"][0] and read(info, "sheets", "--names")["Rows"][0]["Name"] == "01 首层平面.dwg",
      "aliases by default, explicit local Unicode lookup")
check("RecordedId" not in read(info, "sheets", "--project", "1")["Rows"][0], "no present-day status on historic snapshots")
locate = read(info, "links", "--sheet", "S1", "--handle", "a1")["Rows"]
check(len(locate) == 1 and locate[0]["Status"] == "superseded", "only match handle within its own drawing")
check(read(info, "links", "--status", "current")["Rows"][0]["Target"] == locate[0]["Id"], "reconfirmation references original")
branches = {p.name: build(invoke([exporter, p])) for p in (owner/"PlotNib副本").iterdir()}
child = branches["Child"]
rows = read(child, "links", "--inherited")["Rows"]
check({s["Status"] for s in rows} == {"superseded", "revoked"} and all(s["Series"] == info["Baseline"]["Series"] for s in rows),
      "revoked and replaced inherited confirmations retain source series")
check({r["Target"] for r in read(child, "links")["Rows"] if not r["Inherited"]} == {r["Id"] for r in rows},
      "local decisions reference inherited entries")
fresh = read(branches["Reconfirmed"], "links")["Rows"]
check(len(fresh) == 1 and fresh[0]["Action"] == "重新确认" and fresh[0]["Target"] == locate[0]["Id"],
      "inherited reconfirmation can refer to a target outside the worktree")
dirty = branches["Dirty"]
check(dirty["Events"] == {"stale": 2} and dirty["Counts"]["Uncommitted"] == dirty["Counts"]["Paused"] == 1,
      "uncommitted and paused drawings cannot certify associations")
check(branches["Historical"]["Baseline"]["Historical"] and branches["Skipped"]["Baseline"]["Skipped"] == 1,
      "historic fork and skipped stale evidence have separate provenance")
check(scan() == before, "export preserved all project file contents and last-write timestamps")

for bad in (["links", "--handle", "A1"], ["links", "--sheet", "S1' OR 1=1"], ["versions", "--limit", "21"],
            ["sheets", "--project", "p9999"], ["--expect-sha", "0"*64, "summary"]):
    check(invoke([*cli, "--cache", key, *bad], accepted=False), "reject " + bad[0] + " invalid arguments")
for value in (r"\\other\share\db.sqlite3", str(cache/"fake.db"), "file:db?mode=rw"):
    check(invoke([*cli, "--cache", value, "summary"], accepted=False), "reject database path or URI")
check(invoke([*cli, "--cache", key, "summary"], home=r"\\other\share", accepted=False), "reject remote cache before any SQLite read")
for bad in [b"", raw.replace(b'"Format":', b'"Format":"bad","Format":', 1), raw.replace(b'"Current":true', b'"Current":null'),
            raw.replace(b'"Number":2,', b'"Number":0,'), raw.replace(b'"PlanHandle":"A1"', b'"PlanHandle":"XX"')]:
    check(invoke([*cli, "rebuild"], bad, False), "reject invalid or contradictory transport")

file = cache / (key + ".sqlite3")
stamp = file.stat().st_mtime_ns
check(build(raw) == info and file.stat().st_mtime_ns == stamp, "identical cache is reused without overwriting")
file.rename(cache/"saved-copy")
with ThreadPoolExecutor(max_workers=2) as pool:
    rebuilt = list(pool.map(build, (raw, raw)))
check(rebuilt == [info, info] and not list(cache.glob("*.partial")), "two CLI processes can publish the same fresh snapshot")
check(file.read_bytes() == (cache/"saved-copy").read_bytes(), "removed cache rebuilds deterministically")
file.rename(cache/"rebuilt-copy")
file.write_bytes(b"unrelated user file")
check(invoke([*cli, "--cache", key, "summary"], accepted=False) and invoke([*cli, "rebuild"], raw, False)
      and file.read_bytes() == b"unrelated user file", "foreign file is neither queried nor overwritten")
file.rename(cache/"foreign")
try:
    os.link(cache/"saved-copy", file)
except PermissionError as e:
    if e.winerror != 5:
        raise
    print("SKIP hard-link fixture denied by Windows; rerun on a writable NTFS test volume")
else:
    check(invoke([*cli, "--cache", key, "summary"], accepted=False), "reject hard-linked cache even with matching bytes")
other = sqlite3.connect(":memory:")
other.execute("CREATE TABLE unexpected(x)")
blob = other.serialize()
other.close()
alien = sha256(blob).hexdigest()
(cache/(alien+".sqlite3")).write_bytes(blob)
check(invoke([*cli, "--cache", alien, "summary"], accepted=False), "reject foreign schema despite matching checksum")

copy = shutil.copytree(owner/"PlotNib副本"/"Child", root/"Corrupt")
lock = copy/".plotnib"/"writer.lock"
lock.rename(copy/"held")
check(invoke([exporter, copy], accepted=False) and not lock.exists(), "missing lock is not recreated during export")
(copy/"held").rename(lock)
(copy/".plotnib"/"project"/"links.seed").write_bytes(b"damaged")
check(invoke([exporter, copy], accepted=False), "damaged inherited evidence blocks export")
copy = shutil.copytree(owner/"PlotNib副本"/"Reconfirmed", root/"Changed")
next(copy.glob("*.dwg")).write_bytes(b"external edit")
check(invoke([exporter, copy], accepted=False), "a direct unsaved-to-history file change cannot be exported as committed")
print(f"PASS {count} project-index checks")
