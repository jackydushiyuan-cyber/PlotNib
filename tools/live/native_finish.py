"""Opt-in T30 text/dimension conversion on a pinned, isolated drawing. Never edits the source."""
from __future__ import annotations

import argparse
from collections import Counter
import hashlib
import json
import math
from pathlib import Path
import re
import shutil
import sys
import tempfile
import uuid


def need(ok, reason):
    if not ok:
        raise ValueError(reason)


def digest(p):
    h = hashlib.sha256()
    with p.open("rb") as f:
        for chunk in iter(lambda: f.read(1048576), b""):
            h.update(chunk)
    return h.hexdigest()


def handles(ids):
    need(all(isinstance(x, str) and re.fullmatch("[1-9A-Fa-f][0-9A-Fa-f]{0,15}", x)
             for x in ids), "仅允许已核对的十六进制句柄")
    clean = [x.upper() for x in ids]
    need(len(set(clean)) == len(clean), "句柄重复")
    return clean


def command(tool, ids):
    need(tool in ("TTextConv", "TConvDim") and 1 <= len(ids) <= 25, "无效转换请求")
    expr = " ".join(f'(ssadd (handent "{h}") s)' for h in handles(ids))
    return f'((lambda (s) {expr} (command "{tool}" s "") (princ)) (ssadd))\n'


def inspect_command(handle, value=None, *, capture=False):
    # User-positioned text (bit 128), explicit override, inverted or oblique
    # extension origins and non-world normals are deliberately excluded.
    h, = handles([handle])
    if value is not None:
        need(math.isfinite(value) and value > 0, "实测尺寸无效")
    expected = "" if value is None else f"(equal (distance a b) {float(value):.9f} 0.001) "
    output = '(setvar "USERR5" (distance a b))' if capture else '(sssetfirst nil (ssadd e))'
    return ('((lambda (e / d t0 a b mid) (sssetfirst nil nil) '
            '(setq d (entget e) t0 (cdr (assoc 70 d)) a (cdr (assoc 13 d)) b (cdr (assoc 14 d)) mid (cdr (assoc 11 d))) '
            '(if (and (= "DIMENSION" (cdr (assoc 0 d))) (member t0 (list 0 1 32 33)) '
            '(not (assoc -3 (entget e (list "ACAD")))) '
            '(member (cdr (assoc 1 d)) (list nil "" "<>")) '
            '(or (not (assoc 210 d)) (equal (cdr (assoc 210 d)) (list 0.0 0.0 1.0) 0.000001)) '
            '(or (not (assoc 42 d)) (= -1.0 (cdr (assoc 42 d))) (equal (cdr (assoc 42 d)) (distance a b) 0.001)) '
            '(or (= 1 (logand 1 t0)) (and (assoc 50 d) (equal (cdr (assoc 50 d)) (angle a b) 0.000001))) '
            '(equal (caddr a) (caddr b) 0.000001) '
            + expected +
            '(or (and (> (car b) (car a)) (equal (car mid) (* 0.5 (+ (car a) (car b))) 0.01) (equal (cadr b) (cadr a) 0.000001)) '
            '(and (> (cadr b) (cadr a)) (equal (cadr mid) (* 0.5 (+ (cadr a) (cadr b))) 0.01) (equal (car b) (car a) 0.000001)))) '
            + output + ') (princ)) (handent "'+h+'"))\n')


def check_dim(e, scale, style):
    need(scale in (50, 100) and e.ObjectName in ("AcDbAlignedDimension", "AcDbRotatedDimension"),
         "仅接受已预审的正向线性尺寸")
    need(e.StyleName == style and e.TextOverride in ("", "<>") and not e.TextPrefix
         and not e.TextSuffix and e.ToleranceDisplay == 0 and not e.AltUnits
         and e.LinearScaleFactor == 1, "拒绝文字替代、前后缀、公差、极限、换算或不同样式")
    # AcadDimRotated does not expose extension origins via ActiveX.
    # The mandatory entget check in prepare_dims verifies codes 11/13/14.
    if e.ObjectName == "AcDbRotatedDimension":
        return None
    a, b, t = e.ExtLine1Point, e.ExtLine2Point, e.TextPosition
    need(all(len(v) == 3 and all(map(math.isfinite, v)) for v in (a,b,t)), "无法核实尺寸端点")
    k = int(abs(a[0]-b[0]) < 1e-6)
    length = b[k]-a[k]
    need(abs(a[1-k]-b[1-k]) < 1e-6 and abs(a[2]-b[2]) < 1e-6 and length > 0
         and abs(length-e.Measurement) < .001 and abs(t[k]-(a[k]+b[k])/2) < .01,
         "拒绝反向、斜向、手动移字或实测不符的尺寸")
    return length


def audit_delta(before, after, ids, classes):
    fixed = {k:v for k,v in before.items() if k not in ids}
    need(len(before) == len(after) and all(after.get(k) == t for k,t in fixed.items()),
         "数量不符或未选对象发生变化")
    converted = [k for k in after if k not in fixed]
    need(len(converted) == len(ids) and all(after[k] in classes for k in converted),
         "未完整转换为要求的天正对象")
    return converted


def inventory(doc):
    result = {o.Handle.upper():o.ObjectName for o in doc.ModelSpace}
    need(len(result) == doc.ModelSpace.Count and not any("proxy" in c.lower() for c in result.values()),
         "模型清单异常或存在代理对象")
    return result


def convert(job, tool, ids, classes):
    if not ids:
        return []
    before = inventory(job.guard())
    for i in range(0, len(ids), 25):
        job.guard().SendCommand(command(tool, ids[i:i+25]))
        need(job.guard().ModelSpace.Count == len(before), "转换后图元数量异常")
    job.guard().Regen(1)
    return audit_delta(before, inventory(job.guard()), ids, classes)


def prepare_dims(job, ids, scale, style):
    doc = job.guard()
    style = style or doc.HandleToObject(ids[0]).StyleName
    values = {}
    for h in ids:
        e = job.guard().HandleToObject(h)
        value = check_dim(e, scale, style)
        # Read the verified distance in the private copy. Some CAD builds
        # require write access even for a COM Measurement getter.
        saved = doc.GetVariable("USERR5")
        try:
            job.guard().SetVariable("USERR5", -1.0)
            job.guard().SendCommand(inspect_command(h, value, capture=True))
            values[h] = job.guard().GetVariable("USERR5")
            need(math.isfinite(values[h]) and values[h] > 0, "天正未确认尺寸，可能移字、覆盖或逆向")
        finally:
            job.guard().SetVariable("USERR5", saved)
    doc = job.guard()
    old = doc.ActiveDimStyle
    original = doc.GetVariable("DIMTXT")
    name = "PN_T30_" + uuid.uuid4().hex[:10]
    try:
        doc.ActiveDimStyle = doc.DimStyles.Item(style)
        need(not doc.GetVariable("DIMLIM") and not doc.GetVariable("DIMTOL")
             and not doc.GetVariable("DIMFXLON"), "拒绝固定界线长度、极限或公差样式")
        doc.SetVariable("DIMTXT", 2.5*scale*1.36)
        doc.DimStyles.Add(name).CopyFrom(doc)
    finally:
        job.guard().ActiveDimStyle = old
        job.guard().SetVariable("DIMTXT", original)
    for h in ids:
        e = job.guard().HandleToObject(h)
        e.StyleName = name
        e.TextOverride = ""
        e.Update()
        need(not e.TextOverride and e.StyleName == name, "尺寸样式校正失败")
    return dict(style=style, created=name, values=values, scale=scale)


def run(a):
    need(sys.platform == "win32" and a.pid > 0, "需要 Windows 及已核对的天正建筑 PID")
    src = Path(a.source).absolute()
    need(src.suffix.lower() == ".dwg" and not src.drive.startswith("\\") and src.resolve() == src
         and src.is_file() and digest(src) == a.sha256.lower(), "源文件路径或摘要不符")
    ids = handles(a.dim)
    need((a.text or ids) and (not ids or a.scale in (50, 100)), "指定 --text 或 --dim 句柄及 --scale")
    root = Path.home()/"AppData/Local/CodexCAD/AutoCAD-2024/T30-Draft-1.0"
    need((root/"t30_engine.py").is_file(), "未安装本机适配器")
    sys.path.insert(0, str(root))
    from t30_engine import Job, idle, status, bounds, matches
    from t30_session import inventory as windows, choose, connect, reservation, assert_identity
    from t30_busy import admission
    target = choose(windows(), a.pid, "architecture")
    with reservation(a.pid), admission(target["hwnd"]):
        app = connect(target)
        state = status(app)
        need(state["ready"] and state["mode"] == "architecture", "目标天正建筑未就绪")
        need(not any(d.FullName and Path(d.FullName) == src for d in app.Documents), "请先核对并关闭同实例中的源图")
        folder = Path(tempfile.mkdtemp(prefix="NativeFinish-", dir=str(src.parent)))
        seed, out = folder/"before.dwg", folder/"native.dwg"
        print("独立工作目录", folder, file=sys.stderr, flush=True)
        with src.open("rb") as inp, seed.open("xb") as dest:
            shutil.copyfileobj(inp, dest)
        need(digest(seed) == a.sha256.lower(), "源图已变化")
        job = Job()
        job.kind, job.a, job.target = "architecture", app, target

        def opened(p):
            assert_identity(app, target)
            app.Documents.Open(str(p))
            job.path = p
            idle(app, 30, expected=p, target=target)
            d = job.guard()
            need(not d.ReadOnly and d.GetVariable("INSUNITS") == 4, "目标须为可编辑毫米图")
            return d

        doc = opened(seed)
        model = doc.GetVariable("TILEMODE")
        if not model:
            doc.SetVariable("TILEMODE", 1)
        first = inventory(job.guard())
        texts = [h for h,t in first.items() if a.text and t == "AcDbText"]
        need((texts or ids) and all(first.get(h) in ("AcDbAlignedDimension", "AcDbRotatedDimension")
                                    for h in ids), "没有匹配的模型空间文字或尺寸")
        for h in ids + texts:
            e = doc.HandleToObject(h)
            layer = doc.Layers.Item(e.Layer)
            need(layer.LayerOn and not layer.Lock and not layer.Freeze, "对象在关闭、锁定或冻结图层")
            if e.ObjectName == "AcDbText":
                need("%<" not in e.TextString, "不转换含字段的文字")
        dim_info = prepare_dims(job, ids, a.scale, a.style) if ids else None
        newdims = convert(job, "TConvDim", ids, {"TDbDimension2"})
        newtexts = convert(job, "TTextConv", texts, {"TDbText", "TDbMText"})
        doc = job.guard()
        current = inventory(doc)
        boxes = {h:bounds(doc.HandleToObject(h)) for h in newdims + newtexts}
        if not model:
            doc.SetVariable("TILEMODE", 0)
        doc.Regen(1)
        need(not out.exists(), "目标已存在")
        job.guard().SaveAs(str(out), 60)
        job.path = out
        need(job.guard().Saved, "保存未完成")
        job.guard().Close(False)
        idle(app, 25, target=target)
        doc = opened(out)
        need(inventory(doc) == current, "重开对象清单不符")
        for h, box in boxes.items():
            need(matches(bounds(doc.HandleToObject(h)), box), "重开对象范围不符")
        job.guard().Close(False)
        need(digest(src) == a.sha256.lower(), "原图发生变化，停止验收")
        report = dict(sourceSHA256=a.sha256.lower(), file=str(out), sha256=digest(out),
                      before=Counter(first.values()), reopened=Counter(current.values()), textHandles=newtexts,
                      dimensionHandles=newdims, dimensionReview=dim_info, acceptance="待核",
                      note="待复核文字内容、字高、尺寸界点、读数、布局与打印效果。")
        with (folder/"finish.json").open("x", encoding="utf8") as f:
            json.dump(report, f, ensure_ascii=False, indent=2)
        return report


if __name__ == "__main__":
    cli = argparse.ArgumentParser(description=__doc__, allow_abbrev=False)
    cli.add_argument("source")
    cli.add_argument("--pid", type=int, required=True)
    cli.add_argument("--sha256", required=True)
    cli.add_argument("--text", action="store_true", help="转换模型空间普通单行文字")
    cli.add_argument("--dim", action="append", default=[], help="已核实的尺寸句柄，可重复")
    cli.add_argument("--scale", type=int, choices=[50, 100])
    cli.add_argument("--style")
    try:
        print(json.dumps(run(cli.parse_args()), ensure_ascii=False, indent=2))
    except Exception as exc:
        sys.exit(f"未通过，保留独立工作目录。检查宿主，禁止自动重发。{exc}")
