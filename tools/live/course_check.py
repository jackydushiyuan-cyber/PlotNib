"""Small read-only AutoCAD evidence reader for the five-sheet course profile.

This is not a general DXF engine. It reads model space, attributes, ordinary
inserts and linear dimensions only. Unrecognised conventions require review.
"""
from __future__ import annotations
from collections import Counter
import hashlib
import math
from pathlib import Path
import re

MAX_DXF = 64*1024*1024


def need(ok, message):
    if not ok:
        raise ValueError(message)


def records(path):
    need(0 < path.stat().st_size <= MAX_DXF and not path.is_symlink(),"请提供 AutoCAD 导出的普通 ASCII DXF")
    with path.open(encoding="utf-8-sig",errors="replace") as stream:
        fields={}
        for line in stream:
            key=int(line.strip())
            value=next(stream,None)
            need(value is not None,"DXF 末尾缺少组值")
            if key==0:
                if fields:
                    yield fields
                fields={}
            fields.setdefault(key,[]).append(value.rstrip("\r\n"))
        need(fields.get(0)==["EOF"], "DXF 缺少完整的结束记录")
        yield fields


def first(fields,key,default=""):
    return fields.get(key,[default])[0].strip()


def num(e,k,default=0):
    v=float(first(e,k,default) if k in e else default)
    need(math.isfinite(v),"DXF 坐标非有限值")
    return v


def pos(e,k=10):
    return (round(num(e,k),2),round(num(e,k+10),2))


def dim(e):
    # Group 42 is not a reliable replacement for actual extension-line origins.
    a,b=pos(e,13),pos(e,14)
    axis=num(e,50)%180
    if int(num(e,70))&7==1:
        axis=math.degrees(math.atan2(b[1]-a[1],b[0]-a[0]))%180
    j=1 if abs(axis-90)<0.01 else 0 if min(axis,180-axis)<0.01 else None
    if j is None:
        return None
    low,high=sorted([round(a[j]),round(b[j])])
    return j,low,high,round(a[1-j]),round(b[1-j]),first(e,1)


def parse(path):
    values=dict(blocks=[],texts=[],title={},dims=[],ext=[],colors=0,proxies=0,xrefs=[],model=0,
                lines=[],attrs=0,duplicates=[],frame=[],solids=set(),dimLocations=[])
    section=block=""
    for e in records(path):
        k=first(e,0)
        if k=="SECTION":
            section=first(e,2)
        elif k=="ENDSEC":
            section=block=""
        elif section=="BLOCKS":
            if k=="BLOCK":
                block=first(e,2)
                if int(num(e,70))&12:
                    values["xrefs"].append(block)
            elif k=="ENDBLK":
                block=""
            elif k in ("SOLID","HATCH","TRACE"):
                values["solids"].add(block)
        elif section=="ENTITIES" and num(e,67)==0:
            values["model"]+=1
            if num(e,62,256)!=256 or 420 in e:
                values["colors"]+=1
            if k=="ACAD_PROXY_ENTITY":
                values["proxies"]+=1
            if k=="DIMENSION" and (int(num(e,70))&7) in (0,1):
                d=dim(e)
                if d:
                    values["dims"].append(d)
                    values["dimLocations"].append((*d[:3],pos(e)[1-d[0]]))
            if k in ("TEXT","MTEXT"):
                values["texts"].append((first(e,1),*pos(e)))
            if k=="INSERT":
                values["blocks"].append((first(e,2),*pos(e)))
            if k=="ATTRIB":
                key=first(e,2)
                if key in values["title"]:
                    values["duplicates"].append(key)
                values["title"][key]=first(e,1)
                values["attrs"]+=1
            if k in ("LWPOLYLINE","LINE"):
                pts=[pos(e),pos(e,11)] if k=="LINE" else list(zip(map(float,e.get(10,[])),map(float,e.get(20,[]))))
                if k=="LWPOLYLINE" and int(num(e,70))&1 and pts:
                    pts.append(pts[0])
                values["lines"].extend(zip(pts,pts[1:]))
                if "图框" in first(e,8) or "FRAME" in first(e,8).upper():
                    values["frame"].extend(pts)
                values["ext"].extend(pts)
    need(values["model"]>0,"缺少模型空间实体")
    return values


def is_view_ok(text, sheet):
    found=re.search(r'\("?VIEW"?\s+1\s+\(([-.\d]+)\s+([-.\d]+)[^)]*\)\s+([.\d]+)\)',text)
    pts=sheet["frame"] or sheet["ext"]
    if not found or not pts:
        return None
    x,y,h=map(float,found.groups())
    # Horizontal check is conservative for the A2 landscape frame at 1.42:1.
    return h>0 and all(abs(py-y)<=h*.501 and abs(px-x)<=h*.715 for px,py in pts)


def decode(path):
    need(not path.is_symlink() and 0<path.stat().st_size<=8*1024*1024,"AutoCAD 日志为空或过大")
    data=path.read_bytes()
    if b"\0" in data[:128]:
        return data.decode("utf-16-le",errors="replace")
    try:
        return data.decode("utf-8-sig")
    except UnicodeDecodeError:
        return data.decode("gb18030",errors="replace")


def audit_result(text):
    result=re.findall(r"共发现\s*(\d+)\s*个错误[，,]\s*已修复\s*(\d+)|\b(\d+)\s+errors? found[,\s]+(\d+)\s+fixed",text,re.I)
    if not result:
        return None
    return all(int(n or 0)==0 for row in result for n in row)


def has(sheet,j,start,end,edge=None,tolerance=1):
    a,b=sorted((start,end))
    return any(k==j and abs(p-a)<=tolerance and abs(q-b)<=tolerance
               and (edge is None or (abs(u-edge)<=tolerance and abs(v-edge)<=tolerance))
               for k,p,q,u,v,_ in sheet["dims"])


def span_ok(sheet,j,start,end,edge):
    # A manually split terminal (e.g. pier + wall) must close exactly at the same endpoints.
    pts={round(start)}
    for k,a,b,u,v,_ in sorted(sheet["dims"]):
        if k==j and a in pts and b<=end and abs(u-edge)<=1 and abs(v-edge)<=1:
            pts.add(b)
    return round(end) in pts


def chain(sheet,points,axis,edge):
    return all(span_ok(sheet,axis,p,q,edge) for p,q in zip(points,points[1:]))


def numbers(sheet):
    return Counter(b-a for _,a,b,_,_,_ in sheet["dims"])


def titles_ok(sheet, i, course, model, pack):
    fields=("COURSE","COLLEGE","MAJOR","PROJECT","STRUCTURE","FIRE_RATING","STUDENT","STUDENT_ID",
            "SHEET_NAME","TEACHER","YEAR","SHEET_NO","TERM","SIZE","SCALE")
    tt=sheet["title"]
    if not all(tt.get(k) for k in fields):
        return None,None
    txt=pack.normalize("".join(tt[k] for k in fields))
    digest=dict(length=len(txt),sha256=hashlib.sha256(txt.encode()).hexdigest())
    no=tt["STUDENT_ID"]
    ok=(not set(fields).intersection(sheet["duplicates"]) and tt["SHEET_NAME"]==course.SHEETS[i-1]
        and tt["SHEET_NO"]==f"建施-{i:02}" and pack.normalize(tt["SCALE"])==f"1:{course.SCALES[i-1]}"
        and tt["SIZE"].upper()=="A2" and "框架" in tt["STRUCTURE"] and "二级" in tt["FIRE_RATING"]
        and bool(re.fullmatch("[0-9]+",no)) and (int(no[-1])%2==int(model["components"]["slab"]==130)))
    return ok,digest


def walls_ok(sheet,g):
    l,b,r,t=g["outline"]
    return all(has(sheet,j,p,q) for j,p,q in ((0,l,l+250),(0,r-250,r),(1,b,b+250),(1,t-250,t)))


def perimeter_ok(sheet, grid):
    """An interior hatch chain or a repeat on one side cannot stand in for the opposite side."""
    l,b,r,t=grid["outline"]
    for j,axis,low,high,left,right in ((0,grid["x"],b,t,l,r),(1,grid["y"],l,r,b,t)):
        for u,v in [*zip(axis,axis[1:]),(left,right)]:
            offsets=[pos for k,p,q,pos in sheet["dimLocations"] if (k,p,q)==(j,u,v)]
            if not offsets or not min(offsets)<low or not max(offsets)>high:
                return False
    return True


def validate_model(model, docs, add):
    g,stair,entry,roof=model["grid"],model["stair"],model["entry"],model["roof"]
    l,b,r,t=g["outline"]
    xs,ys=g["x"],g["y"]
    f,s,e,d,z=docs
    def words(sheet):
        return [re.sub(r"\s+","",t) for t,_,_ in sheet["texts"]]
    def distance(sheet,left,right):
        return any((abs(x-left)<1 and abs(y-right)<1) for a,b in sheet["lines"] for x,y in (a,b))
    for no,doc in [(1,f),(5,z)]:
        add(f"0{no} 四边墙厚",walls_ok(doc,g),"按尺寸的两个界点核对四侧 250，允许在不同位置直接标厚")
        add(f"0{no} 四边轴距和总长",perimeter_ok(doc,g),"逐跨核对两侧的尺寸线位置和总长，需另看字距和界线避让")
    for axis,edge,label in [(0,b,"南"),(0,t,"北"),(1,l,"西"),(1,r,"东")]:
        low,high=(b,t) if axis else (l,r)
        points={low+250,high-250}
        for w in model["labels"]:
            if w["vertical"]!=bool(axis) or abs((w["x"] if axis else w["y"])-edge)>126:
                continue
            p=w["y"] if axis else w["x"]
            points.update((p-w["width"]/2,p+w["width"]/2))
        if not axis:
            # Any split before the first window and after the last is valid. The last north pier is critical.
            if edge==t:
                a=max(points-{high-250})
                ok=span_ok(f,0,a,high,edge) or (span_ok(f,0,a,high-250,edge) and has(f,0,high-250,high))
                add("01 北侧 C8 末段",ok,f"窗右边至外皮 {high-a:g} mm，可分为墙垛和墙厚")
        points=sorted(points)
        # The first and last pier may start at the inner or outer wall face.
        inner=chain(f,points[1:-1],axis,edge)
        outer=any(span_ok(f,axis,p,points[1],edge) for p in [low,low+250]) and any(
             span_ok(f,axis,points[-2],q,edge) for q in [high,high-250])
        add(f"01 {label}侧门窗链",inner and outer,"逐段核对外墙与各门窗洞两端，不能只剩一段")
    cw,ch=model["components"]["column"]
    cols=[(a,round(x),round(y)) for a,x,y in f["blocks"] if a.startswith("框架柱")]
    add("01 轴柱与实填",({(x,y) for _,x,y in cols}=={(x,y) for x in xs for y in ys}
        and all(a in f["solids"] and f"{cw}x{ch}" in a.lower() for a,_,_ in cols) and len(cols)==32) if cols else None,
        f"识别框架柱 {len(cols)} 个。柱网 8×4，截面 {cw}×{ch}，按柱块定义查找实填实体")
    add("01 入口坡道与台阶",all(n in numbers(f) for n in [entry["landing"],entry["width"],entry["run"],700])
        and any("1:12" in t for t in words(f)),"核对 1500、1850、5400、700 及坡比。净宽、转向和门扇需另核")
    for room in model["rooms"]:
        if not room.get("seats") or room.get("typicalOnly"):
            continue
        a,h,u,v=room["box"]
        seats=sum("办公桌" in tag and a<x<u and h<y<v for tag,x,y in f["blocks"])
        add("01 "+room["name"]+"桌位",seats==room["seats"] if seats else None,
            f"本次试排 {room['seats']} 席，按房间内可识别的办公桌块读到 {seats} 个。非标准块名需核对")
    up=all(any(t=="上" and xs[i]<x<xs[i+1] and y>ys[2] for t,x,y in f["texts"]) for i in stair["bays"])
    add("01 首层双梯",up and not any(t=="下" and y>ys[2] for t,_,y in f["texts"]),
        "逐个检查北侧两梯的上行文字，排除入口坡道的上行标记")
    add("01、02 与 04 详图号",all("04" in words(q) and "1" in words(q) for q in (f,s)) and
        any(t.replace("，",",")=="01,02" for t in words(d)),"核对 1/04 与 1/01,02 文字。引线落点仍需目视确认")
    add("02 雨棚出挑",has(s,0,b-entry["canopy"],b,entry["canopyTop"]),
        "按雨棚顶两端量到墙面，不能取雨水管边缘或只改数字")
    add("02、04 级高和梯段",numbers(s)[1800]>=8 and numbers(s)[3300]>=1 and
        numbers(d)[3300]>=3 and numbers(d)[stair["flight"]]>=6 and numbers(d)[150]>=3,
        f"半层 1800，梯段投影 3300，三幅梯宽 {stair['flight']}、梯井 150")
    add("04 三幅楼梯方向",words(d).count("上")==2 and words(d).count("下")==2 and all(
        x in words(d) for x in ("首层楼梯平面图","标准层楼梯平面图","顶层楼梯平面图")),
        "首层上、标准层上下、顶层下。按三幅图标题和方向文字计数")
    expected=Counter((o["mark"],o["x"]) for o in model["facade"] if o["ground"])
    def windows(doc,stem,y):
        return Counter((a.split("-")[1],round(x)) for a,x,z in doc["blocks"]
                       if a.startswith(stem+"-") and abs(z-y)<1 and a.split("-")[1] in ("C2","C6"))
    plan=windows(f,"平面窗",g["outerWallCenters"][1])
    facade=windows(e,"立面窗",900)
    add("01、03 临街首层窗",plan==facade==expected if plan and facade else None,
        f"按窗型与中心线比对。本次应有 {sum(expected.values())} 处 C2/C6，平面 {sum(plan.values())}，立面 {sum(facade.values())}")
    add("03 窗台和窗顶界点",all(has(e,1,k+900,k+2900,model["facade"][0]["x"]-model["facade"][0]["width"]/2)
        for k in range(0,18000,3600)),"按首列窗边核对五层竖向尺寸的取点")
    add("03 雨棚和勒脚标高",all(t in words(e) for t in ("3.100","0.500")),"核对两处数值，另看三角符号落点")
    pipes=roof["pipes"]
    seen=Counter((round(x),round(y)) for a,x,y in z["blocks"] if a.startswith("雨水口"))
    positions=Counter((x,edge+sign*(roof["parapet"]+roof["gutter"]//2))
                      for x in pipes for edge,sign in [(b,1),(t,-1)])
    add("05 雨水口与管间距",seen==positions and all(has(z,0,x,y) for x,y in zip(pipes,pipes[1:]))
        and any("DN100" in v and "8组" in v for v in words(z)) if seen else None,
        f"预期两侧各四组。读到 {sum(seen.values())} 处，校对管位、间距界点和总数")
    x,y,w,h=roof["hatch"]
    add("05 上人孔与定位",has(z,0,x,x+w) and has(z,1,y,y+h) and
        has(z,1,ys[2],y) and has(z,0,max(u for u in xs if u<x),x)
        and all(distance(z,a,c) for a in (x,x+w) for c in (y,y+h)),
        "按所选楼梯间取轴线和洞口四角，校对 700、600、900×900")
    add("05 坡度与分水线",all(t in words(z) for t in ("1%","2%","分水线")),
        "仅核文字存在。沿箭头到雨水口的连续性和排水能力另核")


def inspect(course, pack, state, root):
    import json
    root=Path(root)
    model=course.contract(state["answers"],state["picked"])
    records=sorted(state["reports"]["cad"],key=lambda f:f["name"])
    pack.check_names(course,records)
    docs,rows,titles,files=[],[],[],[]
    manifest=root/"evidence.json"
    if manifest.is_file():
        need(not manifest.is_symlink() and manifest.stat().st_size<32768,"核验清单异常")
        expected=json.loads(manifest.read_text(encoding="utf-8-sig"))
        need(type(expected) is dict and expected.get("selection")==model["id"],"实测记录对应另一个方案")
    def add(title,ok,note):
        rows.append(dict(group="课设",title=title,status="待核" if ok is None else "通过" if ok else "未通过",evidence=note))
    for i,f in enumerate(records,1):
        folder=root/str(i)
        source=folder/"input.dwg"
        log=folder/"log"
        dxf=folder/"read.dxf"
        need(source.is_file() and not source.is_symlink() and source.stat().st_size==f["size"]
             and hashlib.sha256(source.read_bytes()).hexdigest()==f["sha256"],f"第 {i} 图核验副本与登记文件不一致")
        text=decode(log)
        q=parse(dxf)
        docs.append(q)
        result,signature=titles_ok(q,i,course,model,pack)
        titles.append(signature)
        add(f"0{i} 图签",result,"图名、图号、图幅、比例、分组及 15 个图签字段。空缺待核")
        add(f"0{i} AutoCAD AUDIT",audit_result(text),"在独立 DWG 副本读取报告，未执行修复")
        add(f"0{i} 首屏范围",is_view_ok(text,q),"模型空间重开视野与图框范围，按横向 A2 估算。需另查实际屏幕")
        add(f"0{i} 对象兼容",q["proxies"]==0 and not q["xrefs"],
            f'代理 {q["proxies"]}，外部参照定义 {len(q["xrefs"])}。仍需在无天正环境检查显示')
        add(f"0{i} 按层颜色",None if q["colors"] else True,
            f'模型空间直接指定颜色 {q["colors"]} 处，另核图块内部样式')
        overrides=[d for d in q["dims"] if d[-1] and "<>" not in d[-1]]
        add(f"0{i} 尺寸数值",None if overrides or not q["dims"] else True,
            f'直线尺寸 {len(q["dims"])} 个，未引用实测值的替代文字 {len(overrides)} 个')
        files.append(dict(dwg=f["sha256"],dxf=hashlib.sha256(dxf.read_bytes()).hexdigest(),
                          log=hashlib.sha256(log.read_bytes()).hexdigest(),entities=q["model"]))
    if manifest.is_file():
        actual={f"{i}/{name}":f[k] for i,f in enumerate(files,1) for name,k in
                (("input.dwg","dwg"),("read.dxf","dxf"),("log","log"))}
        need(expected.get("files")==actual,"AutoCAD 核验记录已经变化，请重新扫描五图")
    common=("COURSE","PROJECT","STUDENT","STUDENT_ID","TEACHER","COLLEGE","MAJOR","TERM","YEAR","STRUCTURE","FIRE_RATING")
    add("五图图签一致性",all(len({s["title"].get(k) for s in docs})==1 for k in common)
        if all(titles) else None,"同名字段逐字比较，不把个人图签值写入核查摘要")
    validate_model(model,docs,add)
    return dict(format="plotnib/course-check/1",selection=model["id"],files=files,titles=titles,rows=rows,
                summary=dict(Counter(r["status"] for r in rows)))


MANUAL=["桌面 AutoCAD 同次多选重开和显示","手改项与原生对象复核","纸面缩放、引线与标注避让"]


def merge_audit(s,payload,course):
    checks=s.get("courseChecks")
    if checks:
        need(checks["selection"]==s["picked"]["id"] and [f["dwg"] for f in checks["files"]]==[
            f["sha256"] for f in sorted(s["reports"]["cad"],key=lambda f:f["name"])],
            "核查记录已过期，请对本版 DWG 重新核查")
    machine=checks["rows"] if checks else []
    reserved={(r["group"],r["title"]) for r in machine}
    provided={(r["group"],r["title"]) for r in payload}
    need(not reserved.intersection(provided) and len(provided)==len(payload),"请勿重复或覆盖自动核验项目")
    pending=[dict(group=category,title=name,status="待核",evidence="需人工核对并记录依据，不能由自动检查代替")
             for category,items in [("课设",MANUAL),("规范",course.SAFETY)] for name in items if (category,name) not in provided]
    return [*machine,*payload,*pending]
