"""One T30 strict build into a new drawing. Run only from a trusted local installation."""
from __future__ import annotations

import argparse
import hashlib
import json
import math
from pathlib import Path
import re
import runpy
import subprocess
import sys
import tempfile
import time


route = runpy.run_path(str(Path(__file__).resolve().with_name("native_route.py")))
require = route["require"]
HOME = Path.home()
ADAPTER = HOME / ".codex/skills/autocad-drafting/scripts/t30.py"
HOST_PYTHON = HOME / "AppData/Local/CodexCAD/Yzm889-TianZheng-ai-plugin/.venv/Scripts/python.exe"
ARCH, STRUCT = "architecture", "structure"
FIELDS = {"walls": {"start", "end", "thickness", "height"},
          "openings": {"wall", "offset", "width", "height", "kind"},
          "columns": {"x", "y", "b", "h"},
          "beams": {"start", "end", "b", "h"}}


def mm(n):
    return type(n) in (int, float) and -10**7 <= n <= 10**7 and math.isfinite(n) and round(n, 3) == n


def validate(raw):
    """Only pass numeric geometry and fixed door enums to the local adapter."""
    require(type(raw) is dict, "输入须为构件参数对象")
    if "spec" not in raw:
        raw = dict(spec=raw)
    require(raw.keys() <= {"spec", "discipline", "mode"} and raw.get("mode", "strict") == "strict",
            "只允许 spec、discipline 和 strict 模式")
    spec = raw["spec"]
    require(type(spec) is dict and spec.keys() <= FIELDS.keys() | {"dimensions"}
            and spec.get("dimensions", False) is False, "仅支持原生墙、门窗、柱和梁")
    counts = route["quantities"](raw)
    require(sum(counts.values()) <= 1000, "单次最多 1000 个输入构件")
    discipline = ARCH if "walls" in counts else STRUCT
    allowed = {"walls", "openings", "dimensions"} if discipline == ARCH else {"columns", "beams"}
    require(spec.keys() <= allowed, "建筑和结构按专业分别提交，不自动拆分")
    for key, fields in FIELDS.items():
        for r in spec.get(key, []):
            extra = set()
            if key == "openings":
                require(r.get("kind") in ("door", "window"), "仅支持门窗")
                extra = {"sill"}
                if r["kind"] == "door":
                    extra.update({"side", "hinge", "leaves"})
                    require(r.get("side", "left") in ("left", "right")
                            and r.get("hinge", "end") in ("start", "end"), "门扇方向不符")
                    leaves = r.get("leaves", [r.get("width")])
                    require(type(leaves) is list and len(leaves) in (1, 2)
                            and all(mm(v) and v > 0 for v in leaves)
                            and round(sum(leaves), 3) == r.get("width")
                            and (len(leaves) == 1 or "hinge" not in r), "门扇宽度或铰接不符")
                else:
                    require("sill" in r, "窗须给出窗台高")
                require(type(r.get("wall")) is int and 0 <= r["wall"] < len(spec["walls"]), "开洞须指定有效的宿主")
            require(fields <= r.keys() <= fields | extra, f"{key} 缺少尺寸或含未允许字段")
            for field, value in r.items():
                if field in ("kind", "leaves", "side", "hinge"):
                    continue
                if field in ("start", "end"):
                    require(type(value) is list and len(value) == 2 and all(map(mm, value)), "端点须为二维毫米坐标")
                else:
                    require(mm(value) and (field in ("x", "y", "wall") or
                            (value >= 0 if field == "sill" else value > 0)), "无效的毫米参数")
            if "start" in r:
                route["axis"](r["start"], r["end"])
    return dict(spec=spec, discipline=discipline, mode="strict")


def local_file(path, name):
    p = Path(path)
    require(p.is_absolute() and p.name.lower() == name and not p.drive.startswith("\\"),
            f"必须指定本机 {name} 绝对路径")
    resolved = p.resolve(strict=True)
    require(not resolved.drive.startswith("\\") and resolved.name.lower() == name and resolved.is_file(),
            "无效本机文件")
    return resolved


def invoke(python, adapter, action, *, pid=None, spec=None):
    require(action in ("instances", "status", "preview", "draw")
            and ((pid is not None) == (action in ("status", "draw")))
            and ((spec is not None) == (action in ("preview", "draw"))), "无效适配器操作")
    argv = [str(python), "-I", "-B", "-X", "utf8", str(adapter), action]
    if spec is not None:
        argv.append(str(spec))
    if pid is not None:
        argv.extend(("--pid", str(pid)))
    # The T30 adapter owns its drawing timeout and preserves partial checkpoints.
    proc = subprocess.run(argv, stdin=subprocess.DEVNULL, stdout=subprocess.PIPE,
                          stderr=subprocess.PIPE, shell=False, cwd=str(adapter.parent),
                          creationflags=getattr(subprocess, "CREATE_NO_WINDOW", 0),
                          timeout=None if action == "draw" else 60)
    require(0 < len(proc.stdout) <= 16*1024*1024, "本机适配器未返回有效结果")
    data = json.loads(proc.stdout.decode("utf-8-sig"))
    require(type(data) is dict, "宿主返回类型有误")
    if proc.returncode or data.get("ok") is not True or data.get("timeout") or data.get("error"):
        info = {k: data[k] for k in ("error", "reason", "stage", "started", "saved", "file") if k in data}
        raise ValueError(f"{action} 未成功。{json.dumps(info, ensure_ascii=False)[:850]}")
    return data


def select(inventory, pid, discipline):
    hosts = inventory["instances"]
    require(isinstance(hosts, list) and all(type(h) is dict and route["pos"](h["pid"]) for h in hosts),
            "无法确认全部宿主")
    matches = [h for h in hosts if h["pid"] == pid]
    require(len(matches) == 1, "请核对 PID，禁止改用其他进程")
    h = matches[0]
    require(h["mode"] == discipline and route["pos"](h["hwnd"]) and h["visible"] is True
            and h["blocked"] == "" and type(h["linked"]) is bool, "专业或窗口不符，请先确认宿主空闲")
    require(len(hosts) == 1 or h["linked"], "多窗口必须在指定目标启用 T30LINK")
    return h


def file_sha(path):
    h = hashlib.sha256()
    with path.open("rb") as f:
        for chunk in iter(lambda: f.read(1024*1024), b""):
            h.update(chunk)
    return h.hexdigest()


def verify_bounds(rows):
    # Require measured WCS extents in addition to requested dimensions in the report.
    walls = {r["index"]: r for r in rows if r["type"] == "TDbWall"}
    close = route["close"]
    for r in rows:
        owner = r if r["type"] == "TDbWall" else walls[r["wall"]]
        p, q = owner["start"], owner["end"]
        k = route["axis"](p, q)
        j = 1-k
        a, b = r["bbox"]
        require(len(a) == len(b) == 3 and all(type(x) in (int, float) and math.isfinite(x) for x in a+b)
                and a[k] < b[k] and a[j] < b[j], "缺少实测包围范围")
        if r["type"] == "TDbWall":
            require(close(a[k], min(p[k], q[k])) and close(b[k], max(p[k], q[k]))
                    and close(a[2], 0) and close(b[2], r["height"]), "墙体实测范围或高度不符")
        else:
            require(close((a[k]+b[k])/2, r["point"][k]) and close(b[k]-a[k], r["width"]),
                    "门窗实测位置或宽度不符")
            if r["kind"] == "门":
                left = (q[k] > p[k]) == (k == 0)
                inside = (r["side"] == "left") == left
                require(close((a if inside else b)[j], p[j]) and
                        close(b[j]-a[j], .975*max(r["leaves"]), .1), "门扇实测开向或宽度不符")
                continue
        require(close((a[j]+b[j])/2, p[j]) and close(b[j]-a[j], owner["thickness"]), "墙或窗实测厚度不符")


def verify_saved(request, draw, report_started):
    disc = request["discipline"]
    pid = request["targets"][disc]
    host = next(h for h in request["hosts"] if h["pid"] == pid)
    require(draw["mode"] == disc and draw["pid"] == pid and draw["hwnd"] == host["hwnd"]
            and draw["route"] == host["route"] and draw["file"] == draw["reopened"], "重开身份不符")
    path = Path(draw["file"])
    require(path.is_absolute() and not path.drive.startswith("\\") and path.suffix.lower() == ".dwg"
            and Path(draw["report"]) == path.parent/"核验.json", "新图或报告路径无效")
    folder = path.parent
    # T30 generates these names in its own new project folder, never a caller-supplied target.
    prefix = "天正建筑" if disc == ARCH else "天正结构"
    m = re.fullmatch(prefix+r"_[0-9]{8}_[0-9]{6}_([0-9a-f]{7})", folder.name)
    require(m and path.name == prefix+"平面_"+m.group(1)+".dwg", "未识别独立宿主目录或新图名称")
    raw, record = folder/"输入.json", folder/"核验.json"
    for f in (raw, path, record):
        require(f.resolve(strict=True) == f and f.is_file() and f.stat().st_nlink == 1
                and f.stat().st_mtime_ns >= report_started-2_000_000_000, "输出文件异常或为旧记录")
    cfg = route["read_json"](raw)
    require(cfg == {k:request[k] for k in ("mode", "discipline", "spec")}, "保存的原始输入与本次请求不符")
    first = file_sha(path)
    with path.open("rb") as f:
        require(f.read(6) in (b"AC1027", b"AC1032") and path.stat().st_size > 1024, "无效原生 DWG 文件")
    report_sha = file_sha(record)
    report = route["read_json"](record)
    for key in ("ok", "mode", "file", "reopened", "native", "cad_details", "entities", "warnings",
                "report", "pid", "hwnd", "route"):
        require(report[key] == draw[key], "适配器输出与磁盘报告不一致")
    objects, details = report["objects"], report["details"]
    require(type(objects) is list and type(details) is list and report["cad_details"] == len(details)
            and len(objects)+len(details) == report["entities"], "重开清单不完整")
    names = [x["handle"].upper() for x in objects+details]
    require(len(set(names)) == len(names), "重开对象句柄重复")
    permitted = {("AcDbLine","leader"), ("AcDbText","label"), ("AcDbAlignedDimension","dimension")}
    require(not details or (disc == STRUCT and all((x["type"], x["role"]) in permitted for x in details)),
            "发现未允许的普通对象，不能确认全部原生构件")
    proof = route["verify"](request, report, file_sha(path), first)
    if disc == ARCH:
        verify_bounds(objects)
    require(file_sha(record) == report_sha, "核验期间报告发生变化")
    return dict(ok=True, file=str(path), report=str(record), reportSha256=report_sha,
                pid=pid, hwnd=host["hwnd"], cadDetails=len(details), **proof)


def build(raw, pid, *, python=HOST_PYTHON, adapter=ADAPTER, preview_only=False):
    request = validate(raw)
    require(route["pos"](pid), "请明确指定天正 PID")
    require(sys.platform == "win32", "原生创建需要本机 Windows 天正环境，未调用宿主")
    python = local_file(python, "python.exe")
    adapter = local_file(adapter, "t30.py")
    disc = request["discipline"]
    hosts = invoke(python, adapter, "instances")
    chosen = select(hosts, pid, disc)
    status = invoke(python, adapter, "status", pid=pid)
    expected = "T30LINK" if chosen["linked"] else "COM"
    require(all(status[k] == chosen[k] for k in ("pid", "hwnd", "mode"))
            and status["route"] == expected and status.get("sdi") == 0 and not status["missing"]
            and status["profile"] == ("TArch30V1" if disc == ARCH else "TAsd30V1")
            and status["version"].startswith("24.3"), "宿主专业、窗口或版本与要求不符")
    targets = {disc: pid}
    windows = [dict(h, **status) if h is chosen else h for h in hosts["instances"]]
    context = dict(request, targets=targets, hosts=windows)
    decision = route["plan"](context)
    require(not decision["blocked"] and all(r["state"] == "native_pending" for r in decision["items"]),
            "当前宿主无法以严格模式处理这些构件")
    with tempfile.TemporaryDirectory(prefix="plotnib-t30-") as folder:
        tmp = Path(folder) / "request.json"
        payload = json.dumps(request, ensure_ascii=False, allow_nan=False).encode("utf-8")
        with tmp.open("xb") as stream:
            stream.write(payload)
        preview = invoke(python, adapter, "preview", spec=tmp)
        counts = route["quantities"](request)
        require(preview["mode"] == disc and preview["mode_argument"] == "strict"
                and preview["requires_pid"] is True and preview["tool"] == route["TOOLS"][disc]
                and preview["units"] == "mm" and all(preview["counts"][k] == n for k, n in counts.items()),
                "预检专业、单位、构件数量或原生模式不匹配")
        if preview_only:
            return dict(ok=True, stage="preview", nativeVerified=False, plan=decision,
                        warnings=preview.get("warnings", []))
        current = invoke(python, adapter, "instances")
        require(select(current, pid, disc) == chosen, "绘图前目标窗口或文档状态改变，已停止")
        require(tmp.read_bytes() == payload, "预检后输入发生改变")
        started = time.time_ns()
        try:
            draw = invoke(python, adapter, "draw", pid=pid, spec=tmp)
            return verify_saved(context, draw, started)
        except (ValueError, OSError, TypeError, KeyError, IndexError, AttributeError,
                RecursionError, OverflowError, subprocess.SubprocessError) as exc:
            hint = draw.get("file", "") if "draw" in locals() else ""
            raise ValueError(f"已发出一次绘图请求，先核对当前文档与检查点，勿自动重试。{hint} {exc}") from exc


def main():
    parser = argparse.ArgumentParser(description=__doc__, allow_abbrev=False)
    parser.add_argument("request", help="本机 UTF-8 参数 JSON 或 -")
    parser.add_argument("--pid", type=int, required=True, help="已确认专业的天正宿主 PID")
    parser.add_argument("--adapter", type=Path, default=ADAPTER, help="可信本地 t30.py 绝对路径")
    parser.add_argument("--host-python", type=Path, default=HOST_PYTHON, help="适配器所用可信本地 python.exe 绝对路径")
    parser.add_argument("--preview-only", action="store_true", help="只核对宿主和预检，不创建 DWG")
    args = parser.parse_args()
    try:
        if args.request != "-":
            require(not Path(args.request).absolute().drive.startswith("\\"), "输入须为本机路径")
        result = build(route["read_json"](args.request), args.pid, python=args.host_python,
                       adapter=args.adapter, preview_only=args.preview_only)
    except (ValueError, OSError, TypeError, KeyError, IndexError, AttributeError,
            RecursionError, OverflowError, subprocess.SubprocessError) as exc:
        result = dict(ok=False, nativeVerified=False, error=str(exc), autoRetry=False)
    print(json.dumps(result, ensure_ascii=False, indent=2, allow_nan=False))
    return 0 if result["ok"] else 1


if __name__ == "__main__":
    sys.exit(main())
