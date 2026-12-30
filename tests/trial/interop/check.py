"""Compile the real C# parser and compare it with the Python CLI using synthetic data."""
from copy import deepcopy
import json
import os
from pathlib import Path
import subprocess
import sys
import tempfile

HERE = Path(__file__).resolve().parent
ROOT = HERE.parents[2]
CLI = ROOT / "tools/trial/trial.py"
SOURCES = ("History Changes Journal Ledger Project ProjectRestore Worktrees ObjectLinks "
           "InheritedLinks Proposal TrialPlan").split()
PROJECT, A, B = "d"*64, "a"*64, "b"*64
TITLE = "门窗方案🙂"
PLAN, FRONT = "Plan-首层.dwg", "02 立面𠀀.DWG"
MAX = 1 << 20
LINE = dict(op="line", layer="轴网", a=[-1e9, 0.125], b=[1e9, -1.25])
COPY = dict(op="copy", handle="2a", by=[-210, 75])
MOVE = dict(op="move", handle="2A", by=[0, 450])


def check(valid, why):
    if not valid:
        raise RuntimeError(why)


def wire(data, ascii_only=True):
    return json.dumps(data, separators=(",", ":"), ensure_ascii=ascii_only, allow_nan=False).encode()


def plan(sha, ops, title="图纸修改"):
    return dict(format="plotnib/1", base=sha, title=title, operations=ops)


def baseline(pairs):
    return dict(format="plotnib/trial-base/1", project=PROJECT, code="p0001",
                drawings=[dict(sheet=name, base=sha) for name, sha in pairs])


def batch(selected, title=TITLE):
    return dict(format="plotnib/trial/1", project=PROJECT, title=title,
                drawings=[dict(sheet=name, plan=item) for name, item in selected])


def as_op(op):
    return dict(Kind=op["op"], A=next((op[k] for k in ("a", "center", "at", "by") if k in op), None),
                B=op.get("b"), Points=op.get("points"), Closed=op.get("closed", False),
                Handle=op["handle"].upper() if "handle" in op else None,
                Text=op.get("text"), Block=op.get("block"), Layer=op.get("layer"),
                Scale=op.get("scale", 1), Start=op.get("start", 0), End=op.get("end", 0),
                Radius=op.get("radius", 0), Height=op.get("height", 0), Rotation=op.get("rotation", 0))


def as_trace(selection, title):
    return dict(Project=PROJECT, Title=title, Items=[
        dict(Sheet=name, Plan=dict(Base=p["base"], Title=p["title"], Ops=[as_op(o) for o in p["operations"]]))
        for name, p in selection])


def sized(target):
    # Replacing an ASCII character with a Chinese one adds five wire bytes
    # under ensure_ascii. Tailor an actual 500-operation payload without padding.
    ops = [dict(op="text", layer="墙"*120, text="t"*240, at=[1, 2], height=300, rotation=0)
           for _ in range(500)]
    result = [(PLAN, plan(A, ops))]
    delta = target-len(wire(batch(result)))
    trim = (-delta) % 5
    ops[0]["text"] = "t"*(240-trim)
    left = (delta+trim)//5
    for op in ops:
        n = min(left, len(op["text"]))
        op["text"] = "甲"*n+op["text"][n:]
        left -= n
    check(left == 0 and len(wire(batch(result))) == target, "Invalid size-boundary fixture")
    return result


def invoke(args, expected=0):
    result = subprocess.run(args, capture_output=True, timeout=60)
    check(result.returncode == expected,
          f"{Path(args[0]).name} returned {result.returncode} instead of {expected}: "
          + (result.stderr or result.stdout)[:300].decode("utf-8", errors="replace"))
    return result.stdout


def run(root):
    probe = root/"Probe.exe"
    compiler = Path(os.environ["WINDIR"])/"Microsoft.NET/Framework64/v4.0.30319/csc.exe"
    invoke([compiler, "/nologo", "/codepage:65001", "/utf8output", "/langversion:5", "/platform:x64",
            "/target:exe", "/reference:System.Runtime.Serialization.dll", "/reference:System.Xml.Linq.dll",
            f"/out:{probe}", *[ROOT/"src"/(name+".cs") for name in SOURCES], HERE/"Probe.cs"])
    index, trial = root/"base.json", root/"trial.json"
    default = baseline([(PLAN, A), (FRONT, B), ("副本相同.dwg", A)])
    passed = 0

    def test(label, selected, *, base=default, title=TITLE, names=None, reject=False, cli_only=False):
        nonlocal passed
        index.write_bytes(wire(base))
        command = [sys.executable, "-I", "-B", "-X", "utf8", CLI, "make",
                   "--base", index, "--title", title]
        for i, (name, item) in enumerate(selected):
            file = root/f"proposal {i}.json"
            file.write_bytes(wire(item, False))
            command += ["--drawing", names[i] if names else name, file]
        output = invoke(command, 2 if reject or cli_only else 0)
        if reject or cli_only:
            error = json.loads(output)
            check(error["format"] == "plotnib/trial-error/1" and "drawings" not in error,
                  "CLI emitted an applicable proposal on refusal")
            trial.write_bytes(wire(batch(selected, title)))
        else:
            check(json.loads(output) == batch(selected, title), label+" changed CLI data")
            trial.write_bytes(output)
        if reject:
            invoke([probe, index, trial], 2)
        else:
            parsed = json.loads(invoke([probe, index, trial]))
            check(parsed == as_trace(selected, title), label+" changed semantics after C# parsing")
            if label == "exactly 1 MiB":
                check(len(output) == MAX, "Wire size drift")
        passed += 1
        print("PASS", label)

    all_ops = [LINE, dict(op="circle", layer="轴号", center=[1, 2], radius=1e-6),
               dict(op="arc", layer="门", center=[3, 4], radius=1e8, start=90, end=360),
               dict(op="text", layer="注释", at=[-25, 8], height=1e-5, rotation=-360, text='窗号𠀀 "甲"'),
               dict(op="insert", layer="门窗", block="窗口🙂", at=[0, 0], rotation=360, scale=.0001),
               dict(op="polyline", layer="墙", closed=True, points=[[0, 0], [10, 0], [5, 4]]),
               COPY, COPY, MOVE, dict(op="setText", handle="aB", text="测试"),
               dict(op="setLayer", handle="FFFFFFFFFFFFFFFF", layer="剖面")]
    mixed = [(PLAN, plan(A, all_ops)), (FRONT, plan(B, [MOVE]))]
    test("Chinese and surrogate pairs, ten kinds, repeated copy before move", mixed,
         names=["PLAN-首层.DWG", "02 立面𠀀.dwg"])
    changed = deepcopy(default)
    changed["project"] = B
    index.write_bytes(wire(changed))
    invoke([probe, index, trial], 2)
    print("PASS changed project rechecked after CLI generation")
    passed += 1
    test("shared baseline on distinct drawings", [(PLAN, plan(A, [MOVE])), ("副本相同.dwg", plan(A, [MOVE]))])
    # The portable CLI only ignores ASCII case. The .NET Framework project
    # comparer can resolve additional aliases. Match those spellings explicitly
    # and prove that the CLI does not silently select any of them.
    for left, right in [("σ", "Σ"), ("É", "é"), ("\u1f80", "\u1f88")]:
        actual, alias = left+".DWG", right+".dwg"
        source = baseline([(actual, A)])
        test(f"CLI refuses non-ASCII alias U+{ord(right):04X} accepted by project",
             [(alias, plan(A, [LINE]))], base=source, cli_only=True)
        test(f"same non-ASCII spelling U+{ord(left):04X}, ASCII extension case",
             [(actual, plan(A, [LINE]))], base=source, names=[left+".dwg"])
    distinct = [("ı", "I"), ("ſ", "S"), ("ß", "SS"), ("σ", "ς"), ("\u019b", "\ua7dc"),
                ("\u10d0", "\u1c90"), ("\U00010428", "\U00010400")]
    pairs = [(f"{i}-{letter}.dwg", sha) for i, (a, b) in enumerate(distinct)
             for letter, sha in ((a, A), (b, B))]
    test("distinct project names must not collapse under Python uppercase",
         [(name, plan(sha, [MOVE])) for name, sha in pairs], base=baseline(pairs))
    long_name = "图"*174+"🙂.dwg"
    long_op = dict(op="text", layer="墙"*118+"🙂", text="字"*238+"🙂", at=[0, 0], height=1e6, rotation=0)
    test("UTF-16 length boundaries", [(long_name, plan(A, [long_op], "图"*98+"🙂"))],
         base=baseline([(long_name, A)]), title="批"*138+"🙂")
    lines = [dict(op="polyline", layer="墙", closed=False, points=[[0, 0], [1, 0]]*1000)]*10
    test("2000 vertices per polyline and 20000 per drawing", [(PLAN, plan(A, lines))])
    many = [(f"office-{n}.dwg", A) for n in range(33)]
    selection = [(name, plan(sha, [LINE])) for name, sha in many]
    selection[0] = (many[0][0], plan(A, [LINE]*469))
    test("32 drawings with 500 operations", selection[:32], base=baseline(many))
    test("exactly 1 MiB", sized(MAX))
    test("1 MiB plus one", sized(MAX+1), reject=True)
    test("501 combined operations", [(PLAN, plan(A, [LINE]*250)), (FRONT, plan(B, [LINE]*251))], reject=True)
    selection[0] = (many[0][0], plan(A, [LINE]))
    test("33 drawings", selection, base=baseline(many), reject=True)
    test("title one UTF-16 unit over", mixed, title="批"*139+"🙂", reject=True)
    test("duplicate case variants", [(PLAN, plan(A, [LINE])), (PLAN.upper(), plan(A, [MOVE]))], reject=True)
    test("edited before copying", [(PLAN, plan(A, [MOVE, COPY]))], reject=True)
    test("edited twice with differently cased handle",
         [(PLAN, plan(A, [MOVE, dict(op="setLayer", handle="2a", layer="A")]))], reject=True)
    test("stale drawing", [(PLAN, plan(B, [MOVE]))], reject=True)
    test("unknown drawing", [("unknown.dwg", plan(A, [MOVE]))], reject=True)
    test("NEW in batch", [(PLAN, plan("NEW", [LINE]))], reject=True)
    print(f"PASS {passed} Python CLI and C# interop cases")


if __name__ == "__main__":
    check(os.name == "nt", "Windows with the .NET Framework 4.x x64 compiler required")
    with tempfile.TemporaryDirectory(prefix="dt-trial-interop-") as folder:
        run(Path(folder))
