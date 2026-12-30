"""Read-only T30 planning. Never launches a host, writes drawings, or imports a CAD SDK."""
from __future__ import annotations

import argparse
from collections import Counter, defaultdict
import hashlib
import json
import math
from pathlib import Path
import re
import sys


ARCH, STRUCT = "architecture", "structure"
# Discipline, preferred route, fallback, reason if there is no tested batch writer.
# A readable class or a menu command does not establish native creation support.
PARTS = {
    "grids": (ARCH, "DOTE 轴线和天正轴号", "按真实定位保留轴线及独立轴号块", "优先保留 DOTE 层直线、圆弧和圆，轴号需确认交互排布"),
    "walls": (ARCH, "TDbWall", "按轴偏移，两侧墙边按段关联", ""),
    "openings": (ARCH, "TDbOpening / TDbGroupOpening", "洞口留空，门窗逐樘插块", ""),
    "columns": (STRUCT, "TDbColumn", "按轴插入独立柱块", ""),
    "beams": (STRUCT, "TDbStruBeam", "保留梁边及截面标注", ""),
    "slabs": (STRUCT, "天正板", "楼板闭合轮廓", "当前结构写入接口输出二维板轮廓"),
    "footings": (STRUCT, "天正基础", "基础闭合轮廓", "当前结构写入接口输出二维基础轮廓"),
    "stairs": (ARCH, "TDbRectStair", "按梯段、平台和栏杆拆分", "已能读取梯段属性，尚未验证原生自动建梯"),
    "roof": (ARCH, "天正屋顶和排水", "屋面轮廓、坡向和雨水口分开", "尚未验证屋顶和排水的原生重开"),
    "dimensions": (ARCH, "TDbDimension2", "使用实测 DIMENSION", "TConvDim 转换前核对默认占位符、人工移字和固定长度界线"),
    "notes": (ARCH, "TDbText / TTextConv", "使用可编辑 TEXT 或 MTEXT", "单行文字可转天正文字，勿合并房名和门窗号"),
    "symbols": (ARCH, "天正符号", "独立符号块", "优先 TSection 或 TDbSymbElevation 样件，核实方向、落点、比例和留白"),
    "section": (ARCH, "天正工程剖面", "按平面及标高投影核对剖面", "工程剖切需在宿主确认方向并另存，已提交命令不代表成功"),
    "elevation": (ARCH, "天正工程立面", "核对洞口、分格及标高", "工程立面需在宿主确认并另存，已提交命令不代表成功"),
    "furniture": (ARCH, "天正图库家具", "优先本机图库，逐件 INSERT", "图库来源不代表对象具有天正属性"),
    "fixtures": (ARCH, "天正图库洁具", "逐件插块并核对方向及基点", "尚未验证自动创建天正洁具实体"),
    "titleblock": (ARCH, "天正图签", "可编辑属性块或文字", "尚未验证原生图签和字段自动关联"),
}
TOOLS = {ARCH: "t30_draw_architecture", STRUCT: "t30_draw_structure"}
CLASSES = {"TDbWall": "walls", "TDbOpening": "openings", "TDbGroupOpening": "openings",
           "TDbColumn": "columns", "TDbStruBeam": "beams"}


def require(test, message):
    if not test:
        raise ValueError(message)


def pos(n):
    return type(n) is int and 0 < n < 2**32


def quantities(request):
    require(type(request) is dict and request.keys() <=
            {"mode", "items", "spec", "hosts", "targets", "discipline", "failed"},
            "仅接受绘图需求和本机状态，不接受命令或输出路径")
    require(("spec" in request) != ("items" in request), "请在 spec 或 items 中指定需求")
    if "spec" in request:
        spec = request["spec"]
        require(type(spec) is dict and spec.keys() <= PARTS.keys(), "spec 类别未知")
        counts = {}
        for kind, values in spec.items():
            if kind == "dimensions" and type(values) is bool:
                if values:
                    counts[kind] = 1  # One group, not the number of dimension entities.
                continue
            require(type(values) is list and all(isinstance(v, dict) for v in values), "spec 的各项须为对象列表")
            if values:
                counts[kind] = len(values)
    else:
        counts = {}
        require(type(request["items"]) is list, "items 应为列表")
        for row in request["items"]:
            require(type(row) is dict and set(row) == {"kind", "count"}, "每项仅含 kind 和 count")
            key = row["kind"]
            require(type(key) is str and key in PARTS and key not in counts, "构件类别未知或重复")
            counts[key] = row["count"]
    require(counts and all(pos(n) and n <= 100000 for n in counts.values()), "需要正整数的构件数量")
    require("openings" not in counts or "walls" in counts, "新建门窗须提供宿主墙")
    discipline = request.get("discipline", "auto")
    require(discipline == "auto" or all(PARTS[k][0] == discipline for k in counts), "输入构件与指定专业不一致")
    return counts


def route(request, discipline):
    """hosts is a full inventory joined with explicit status results on PID and HWND."""
    targets = request.get("targets", {})
    hosts = request.get("hosts")
    require(type(targets) is dict and targets.keys() <= TOOLS.keys() and all(map(pos, targets.values())),
            "targets 应按专业提供正整数 PID")
    if hosts is None:
        return "inspect", "先查本机天正实例，不能从安装目录推断就绪状态"
    require(type(hosts) is list and all(type(h) is dict and pos(h.get("pid")) for h in hosts), "宿主记录缺少有效 PID")
    requested = targets.get(discipline)
    candidates = [h for h in hosts if h.get("mode") == discipline]
    if requested is None:
        if not candidates and all(h.get("mode") in TOOLS and not h.get("blocked") for h in hosts):
            return "fallback", "未发现该专业的可用天正窗口，优先启动相应宿主后重新检查"
        return "inspect", "请核对窗口并指定该专业 PID"
    matches = [h for h in hosts if h["pid"] == requested]
    if len(matches) != 1 or matches[0].get("mode") != discipline:
        return "hold", "所选 PID 已失效、重复或专业不符，不能切换到其他进程"
    h = matches[0]
    if h.get("blocked") or h.get("started") or h.get("timeout") or h.get("visible") is False:
        return "hold", "请先检查窗口、对话框与绘图进度，不要重复发送"
    if len(hosts) > 1 and (h.get("linked") is not True or h.get("route") != "T30LINK"):
        return "hold", "多窗口需在目标窗口确认 T30LINK，禁止使用默认 COM"
    if not (h.get("ok") is True and h.get("ready") is True and h.get("available_draw_tool") == TOOLS[discipline]
            and pos(h.get("hwnd")) and not h.get("missing") and h.get("route") in ("COM", "T30LINK")
            and (h["route"] != "T30LINK" or h.get("linked") is True)):
        return "inspect", "请用指定 PID 的 status 核对窗口号、所需模块和专业绘图工具"
    return "native_pending", "预检几何，按原生严格模式另存，重开后核验"


# Real T30 commands available in the host. These need a second, explicit
# construction or verification step, not a downgrade to linework.
NATIVE_STEPS = {
    "columns": "天正建筑中复制并校正经核实的 TDbColumn 原型",
    "grids": "DOTE / TMultAxisDim", "stairs": "TRStair / TSectStair",
    "section": "TBudSect", "elevation": "TBudElev",
    "roof": "TRoflna / TStrm", "notes": "TTextConv",
    "dimensions": "TConvDim", "symbols": "TSection / TMElev",
    "furniture": "天正图库 / TBlkConv", "fixtures": "天正洁具图库或布置洁具",
    "titleblock": "天正图框与图签", "slabs": "天正结构楼板", "footings": "天正结构基础"
}


def plan(request):
    """Produce a plan only. Never accept a host status as proof of a drawing."""
    counts = quantities(request)
    mode = request.get("mode", "prefer")
    require(mode in ("prefer", "strict"), "mode 仅允许 prefer 或 strict")
    failed = request.get("failed", {})
    require(type(failed) is dict and failed.keys() <= TOOLS.keys() and all(
        v in ("unsupported", "started", "timeout", "reopen_failed") for v in failed.values()), "未识别的失败阶段")
    entries = []
    disciplines = {PARTS[k][0] for k in counts}
    routes = {d: route(request, d) for d in disciplines}
    for kind, count in counts.items():
        disc, preferred, alternate, note = PARTS[kind]
        state, reason = routes[disc]
        if failed.get(disc) in ("started", "timeout", "reopen_failed"):
            state, reason = "hold", "上次操作未确认，保留检查点并先核对结果"
        elif (kind == "columns" and state == "fallback" and not failed.get(disc)
              and request.get("discipline", "auto") == "auto" and not failed.get(ARCH)
              and ARCH in request.get("targets", {})):
            # A verified architectural session can host a real structural column.
            # Never silently reconnect to a different PID or claim a verified result.
            disc = ARCH
            state, reason = route(request, ARCH)
            if state == "native_pending":
                state = "native_host_step"
                reason = "先核实柱样件、插入点和截面，重开检查中心、宽深、高度与墙交接"
        elif state not in ("hold", "inspect"):
            if note and state == "native_pending" and kind in NATIVE_STEPS:
                state, reason = "native_host_step", note
            elif failed.get(disc) == "unsupported":
                state, reason = "fallback", "该专业的原生预检已明确拒绝本批几何"
        if state == "fallback" and mode == "strict":
            state = "hold"
        item = dict(kind=kind, count=count, discipline=disc, preferred=preferred,
                    state=state, reason=reason)
        if state == "native_host_step":
            pid = request["targets"][disc]
            host = next(h for h in request["hosts"] if h["pid"] == pid)
            item.update(action=NATIVE_STEPS[kind], pid=pid, hwnd=host["hwnd"], verifyAfterReopen=True)
            if kind in ("dimensions", "notes"):
                item["adapter"] = "native_finish.py"
                item["selection"] = "审核句柄和比例" if kind == "dimensions" else "模型空间普通单行字"
        elif state == "fallback":
            item["alternative"] = alternate
        elif state == "native_pending":
            pid = request["targets"][disc]
            host = next(h for h in request["hosts"] if h["pid"] == pid)
            item.update(tool=TOOLS[disc], pid=pid, hwnd=host["hwnd"], mode="strict")
        entries.append(item)
    return dict(format="plotnib/native-route/1", mode=mode, planOnly=True,
                copyOnly=True, separateDisciplines=len({e["discipline"] for e in entries}) > 1, nativeVerified=False,
                blocked=any(r["state"] in ("inspect", "hold") for r in entries), items=entries,
                delivery="保留原生编辑源图，另出普通副本。重开核对代理、洞口、对象数量和打印结果。")


def close(a, b, tol=.01):
    return (type(a) in (int, float) and type(b) in (int, float)
            and math.isfinite(a) and math.isfinite(b) and abs(a - b) <= tol)


def same(a, b):
    return len(a) == len(b) == 2 and all(close(x, y) for x, y in zip(a, b))


def axis(a, b):
    require(len(a) == len(b) == 2 and (a[0] == b[0]) != (a[1] == b[1]), "仅核对水平或竖直构件")
    return int(a[0] == b[0])


def check_architecture(spec, walls, openings):
    # TGWall can split at junctions. Reconcile actual intervals, not just the class count.
    spans, areas = defaultdict(list), Counter()
    for r in walls:
        ix = r["source_index"]
        require(type(ix) is int and 0 <= ix < len(spec["walls"]), "墙来源无效")
        w = spec["walls"][ix]
        a, b = w["start"], w["end"]
        k = axis(a, b)
        c, d = r["start"], r["end"]
        sign = 1 if b[k] > a[k] else -1
        require(axis(c, d) == k and close(c[1-k], a[1-k]) and (d[k] - c[k])*sign > 0
                and all(close(r[t], w[t]) and w[t] > 0 for t in ("thickness", "height")), "墙轴方向、墙厚或高度不符")
        spans[ix].append(tuple(sorted((c[k], d[k]))))
    for ix, w in enumerate(spec["walls"]):
        a, b = w["start"], w["end"]
        k = axis(a, b)
        left, right = sorted((a[k], b[k]))
        require(spans[ix], "原生墙缺失")
        for start, end in sorted(spans[ix]):
            require(close(start, left), "同一墙轴存在空隙或重叠")
            left = end
        require(close(left, right), "墙轴覆盖不完整")
    for idx, r in enumerate(openings):
        o = spec["openings"][idx]
        w = r["wall"]
        require(type(w) is int and 0 <= w < len(walls) and type(o["wall"]) is int and
                walls[w]["source_index"] == o["wall"] == r["source_wall"], "门窗宿主不符")
        host = spec["walls"][o["wall"]]
        p, q = host["start"], host["end"]
        k = axis(p, q)
        point = list(p)
        point[k] += (1 if q[k] > p[k] else -1)*o["offset"]
        left, right = sorted((walls[w]["start"][k], walls[w]["end"][k]))
        require(r["kind"] == {"door": "门", "window": "窗"}[o["kind"]]
                and same(r["point"], point) and close(r["sill"], o.get("sill", 0))
                and all(close(r[t], o[t]) and o[t] > 0 for t in ("width", "height"))
                and left-.01 <= point[k]-o["width"]/2 and point[k]+o["width"]/2 <= right+.01,
                "洞口类别、尺寸、窗台高、位置或墙段不符")
        group = False
        if o["kind"] == "door":
            leaves = o.get("leaves", [o["width"]])
            group = len(leaves) == 2 and leaves[0] != leaves[1]
            require(r["leaves"] == leaves and r["side"] == o.get("side", "left") and
                    r["hinge"] == ("both" if len(leaves) == 2 else o.get("hinge", "end")), "门扇或开向不符")
        require(r["type"] == ("TDbGroupOpening" if group else "TDbOpening"), "洞口原生类不符")
        areas[w] += o["width"]*o["height"]/1e6
    for i, wall in enumerate(walls):
        require(close(wall["measured_area_m2"], areas[i], .0051), "宿主墙实测洞口面积不符")


def check_structure(spec, columns, beams):
    for i, col in enumerate(columns):
        c = spec["columns"][i]
        require(same(col["center"], [c["x"], c["y"]]) and close(col["b"], c["b"]) and close(col["h"], c["h"]),
                "原生柱位置或截面不符")
    for i, beam in enumerate(beams):
        b = spec["beams"][i]
        p, q = b["start"], b["end"]
        k = axis(p, q)
        lo, hi = beam["bbox"]
        a, z = sorted((p[k], q[k]))
        require(close(beam["b"], b["b"]) and close(beam["h"], b["h"])
                and close(lo[k], a) and close(hi[k], z) and close((lo[1-k]+hi[1-k])/2, p[1-k])
                and close(hi[1-k]-lo[1-k], b["b"]) and close(hi[2]-lo[2], b["h"]), "原生梁位置或截面不符")


def verify(request, report, digest, expected_digest):
    """Compare a trusted adapter's saved/reopened report to the requested spec.

    digest comes from the DWG bytes. expected_digest must be recorded by the
    caller on successful native save, independent of any model-supplied input.
    """
    require(type(digest) is str and re.fullmatch("[0-9a-f]{64}", digest) and digest == expected_digest,
            "源图已变化，须在天正重新读取")
    counts = quantities(request)
    require(request.get("mode", "prefer") in ("prefer", "strict", "auto"), "绘图模式不符")
    require(not request.get("failed"), "请先处理上一轮绘图失败的记录")
    require("spec" in request, "核验必须提供实际构件参数，数量不足以证明正确性")
    require(counts.keys() <= set(CLASSES.values()), "只核验可自动重开的原生构件，其余类别请单独检查")
    kind = report["mode"]
    require(kind in TOOLS and all(PARTS[k][0] == kind for k in counts), "按专业分图核验")
    require(report["ok"] is True and isinstance(report["file"], str) and report["file"]
            and report["file"] == report["reopened"]
            and not report.get("error") and not report.get("timeout"), "缺少保存并重开的天正报告")
    if kind in request.get("targets", {}):
        pid = request["targets"][kind]
        require(pos(pid) and report["pid"] == pid, "报告 PID 不符")
        if "hosts" in request:
            windows = [h for h in request["hosts"] if h["pid"] == pid]
            require(len(windows) == 1 and windows[0]["mode"] == kind and pos(report["hwnd"])
                    and windows[0]["hwnd"] == report["hwnd"], "报告窗口不符")
    rows = defaultdict(list)
    seen = set()
    for r in report["objects"]:
        h = r["handle"].upper()
        require(h not in seen and re.fullmatch("[1-9A-F][0-9A-F]{0,15}", h), "句柄缺失或重复")
        seen.add(h)
        require(r["type"] in CLASSES and type(r["index"]) is int, "非已验证的原生类或序号不符")
        rows[CLASSES[r["type"]]].append(r)
    require(set(rows) == set(counts) and all(map(pos, report["native"].values()))
            and dict(Counter(r["type"] for r in report["objects"])) == report["native"],
            "报告清单、原生类别或数量不符")
    for category, records in rows.items():
        records.sort(key=lambda r: r["index"])
        require(all(r["index"] == i for i, r in enumerate(records)) and
                (category == "walls" or len(records) == counts[category]), "原生对象序号或总数不符")
    if kind == ARCH:
        check_architecture(request["spec"], rows["walls"], rows["openings"])
    else:
        check_structure(request["spec"], rows["columns"], rows["beams"])
    return dict(format="plotnib/native-check/1", nativeVerified=True, drawingSha256=digest,
                scope=counts, native=report["native"], warnings=report.get("warnings", []),
                notice="仅核对所列构件和受信宿主重开报告，未检查兼容副本和打印效果")


def read_json(path):
    def unique(items):
        require(len(dict(items)) == len(items), "JSON 含重复键")
        return dict(items)
    raw = sys.stdin.buffer.read(8_388_609) if path == "-" else None
    if raw is None:
        with Path(path).open("rb") as f:
            raw = f.read(8_388_609)
    require(len(raw) <= 8_388_608, "JSON 超过 8 MiB")
    return json.loads(raw.decode("utf-8-sig"), object_pairs_hook=unique)


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("request", help="UTF-8 JSON，或 - 从标准输入读取")
    parser.add_argument("--report", help="本机 T30 适配器的核验 JSON")
    parser.add_argument("--drawing", help="本机原生 DWG")
    parser.add_argument("--sha256", help="宿主完成重开时留存的 DWG 摘要")
    args = parser.parse_args()
    request = read_json(args.request)
    if not any(v is not None for v in (args.report, args.drawing, args.sha256)):
        result = plan(request)
    else:
        require(all((args.report, args.drawing, args.sha256)), "核验需同时提供 report、drawing、sha256")
        report = read_json(args.report)
        path = Path(args.drawing)
        require(path.suffix.lower() == ".dwg" and Path(report["file"]) == path.absolute(), "报告与指定 DWG 路径不一致")
        sha = hashlib.sha256()
        with path.open("rb") as f:
            first = f.read(6)
            require(first in (b"AC1027", b"AC1032"), "未识别的 DWG 版本")
            sha.update(first)
            for chunk in iter(lambda: f.read(1 << 20), b""):
                sha.update(chunk)
            require(f.tell() > 1024, "DWG 过小")
        result = verify(request, report, sha.hexdigest(), args.sha256)
    print(json.dumps(result, ensure_ascii=False, indent=2, allow_nan=False))
    return 2 if result.get("blocked") else 0


if __name__ == "__main__":
    try:
        sys.exit(main())
    except (ValueError, OSError, TypeError, KeyError, IndexError, AttributeError, RecursionError, OverflowError) as error:
        sys.exit(f"未通过原生检查，未执行绘图。{error}")
