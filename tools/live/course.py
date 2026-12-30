"""An opt-in, millimetre based office course profile. No user data or CAD writes."""
from __future__ import annotations

import hashlib
import itertools
import json
import math
import secrets


PROFILE = "plotnib/course-office/1"
SHEETS = ("首层平面图", "1-1剖面图", "主入口立面图", "楼梯间平面详图", "屋顶排水图")
SCALES = (100, 100, 100, 50, 100)
# End bays, intermediate office bays and central lobby bay. All grids span 44400.
BAYS = {"classic": (7200, 7500, 7800), "broad": (7500, 7200, 7800),
        "even": (7500, 7500, 7200), "middle": (7200, 7800, 7200)}
SECTIONS = {"even": ([550, 650], [300, 700], [200, 450], 120),
            "odd": ([500, 600], [250, 650], [250, 450], 130)}
FIELDS = {
    "grid": ("轴网", dict(classic="中厅 7.8 米", broad="端跨加宽", even="均衡分跨", middle="中段加宽")),
    "program": ("功能分区", dict(west="西侧受理与茶水", east="东侧受理、茶水与卫生间", cross="只对调受理与洽谈", swap="只对调茶水与值班")),
    "desks": ("办公室工位", dict(sides="两侧靠墙", islands="分组相向", rows="同向分列")),
    "windows": ("临街开窗", dict(classic="中段宽窗", regular="等宽分格", ends="端部宽窗")),
    "ramp": ("坡道来向", dict(west="西侧上行", east="东侧上行")),
    "hatch": ("上人孔", dict(west="西楼梯上方", east="东楼梯上方")),
}
KEYS = tuple(FIELDS)
BASE = {k: next(iter(v[1])) for k, v in FIELDS.items()}
WEIGHT = dict(grid=4, program=6, desks=4, windows=4, ramp=2, hatch=1)
# The contents of this list are handed to the drafting assistant, never plotted.
TASKS = {
    "01": [
        "外墙以轴线和柱外皮确定偏心。直墙双边同选，墙柱节点收口，实心柱与原指北针保留。",
        "天正墙门窗优先。洞口按宿主、开向、扇宽回读，窗四线，窗号靠本窗；柜背贴墙，家具逐件插块。",
        "男卫小便器、蹲位隔扇、台盆、茶水槽用授权图库。核对门扇、座椅和柜前活动范围。",
        "四边总长、轴距、洞口细部闭合，逐边直接标墙厚。检查北窗末段、东侧短链、散水、坡道与台阶。",
        "首层两梯仅上行，保留必要梯段扶手，平台下无北门；剖切穿梯段，详图索引 1/04。"],
    "02": [
        "对照首层切线穿楼梯；按所见画梁板、平台、窗台及地面，避免重复的梁柱投影框。",
        "复核休息平台、板厚、屋面、女儿墙与室内外标高；雨棚出挑从墙面量，短尺寸移字不改读数。",
        "梯段、平台与 04 同源，索引 1/04。"],
    "03": [
        "逐洞匹配首层窗和入口。各开启扇按实际类型表示，固定扇留空；双扇门不加无关横线。",
        "尺寸界点取窗台、窗顶。三角标高落到雨棚顶及勒脚，保留必要外装修、坡道、雨水管。"],
    "04": [
        "首层、标准层、顶层三幅分别标上、上下、下；核对等跑级数、梯井、首级与扶手衔接。",
        "按柱墙净距收边，楼梯位置与首层一致。详图号 1，来源图 01、02。"],
    "05": [
        "沿用已定坡向，区分屋面坡与沟坡。逐个校对雨水口、管数、间距、分水线，避窗。",
        "女儿墙四边直接标厚。上人孔单框加交叉线，取洞口边和相邻轴定位，说明引线接角点。"],
}
COMMON = [
    "开始时先读本版依据、复核未决项；按项目选定的专业和图库逐类查原生做法，记录降级原因。",
    "人工调整和本次选区优先。只改独立副本，标注保留公式、移字和原有界点；已手改图不得按新种子覆盖。",
    "图签用同层可改属性，按层着色。图内只留图名比例、必要尺寸与标识，不把审核说明写进图纸。",
    "原生源图与通用版分开。先完成修改，再用桌面 AutoCAD 另存发布，保留真实 TIME，协作耗时另记。",
    "普通 AutoCAD 同次多选重开五图，核图面、填充、字体、代理、外参和 AUDIT。不得关闭安全提示。",
    "核对图签与 A2 五页合订 PDF。提交包仅含五张 AC1027 DWG 和合订 PDF，原始稿及检查记录另存。",
]
SAFETY = ["楼梯敞开及疏散、防火分隔", "垂直交通与无障碍通行", "卫生间通风与设备数量", "屋面排水能力及溢流措施"]


def require(ok, reason):
    if not ok:
        raise ValueError(reason)


def schema():
    def choice(key, label, options, hint):
        return dict(type="choice", id=key, label=label, default=next(iter(options)),
                    options=[dict(value=v, label=t) for v, t in options.items()], hint=hint)
    sources = [
        ("brief", "课设", "五图与构件截面", "房屋建筑学指导书 · 设计内容及图纸要求、尾号表",
         "五层、约 4000 平方米、框架、耐火二级。确认本次任务书相同后再用。尾号决定截面，不参与换方案。", 95),
        ("lecture", "课设", "等跑楼梯", "课堂记录 46:05–46:39",
         "平台下不开门。每层等跑，三幅楼梯平面同源。请核实本课课堂要求。", 90),
        ("delivery", "课设", "提交格式", "指导书末段与本项目交图约定",
         "指导书要求 CAD 2014 或更早及 PDF。本预设另选 A2、五份 AC1027 和一份五页 PDF。", 85),
        ("regulations", "规范", "适用条文待查", "检索本项目所在地及现行专业标准",
         "分别核实防火疏散、无障碍、垂直交通、卫生间及屋面排水。课堂简化不能作为工程结论。", 100)]
    qs = [choice("parity", "任务书尾号分组", {"unset": "请核实", "even": "双号", "odd": "单号"},
                 "双号柱 550×650，单号 500×600。其他截面和板厚随组别一起切换。"),
          choice("detail", "室内布置范围", {"full": "各室布置", "typical": "同功能选一间"},
                 "只减少重复办公室的家具。房间、门窗和设计席位均保留。"),
          choice("seats", "三间办公室试排", {"667": "6 / 6 / 7 席", "666": "6 / 6 / 6 席", "444": "4 / 4 / 4 席"},
                 "按综合、行政、北侧办公室顺序。试排人数需另核实际编制和适用面积。"),
          dict(id="memo", label="手改保留项及本次例外", type="text", optional=True, default="",
               hint="保留意见会随方案交给助手。已有 DWG 的局部改动请走直连会审。")]
    return dict(format="plotnib/questions/1", title="房屋建筑学 · 五层办公楼", questions=qs, sources=[
        dict(id=k, group=g, title=t, reference=r, note=n, priority=p) for k, g, t, r, n, p in sources])


def options():
    return dict(profile=PROFILE, base=BASE, seed=secrets.token_hex(4),
                fields=[dict(key=k, label=t, choices=opts) for k, (t, opts) in FIELDS.items()])


def sha(data):
    return hashlib.sha256(json.dumps(data, sort_keys=True, separators=(",", ":"), ensure_ascii=False).encode()).hexdigest()


def validate_values(v):
    require(type(v) is dict and v.keys() == BASE.keys() and
            all(type(v[k]) is str and v[k] in FIELDS[k][1] for k in KEYS), "方案参数缺失或超范围")


def settings(raw, prior=None):
    require(type(raw) is dict and raw.keys()-{"batch"} == {"base", "locks", "scope", "strength", "seed"}, "请核对换方案设置")
    require(type(raw.get("batch",0)) is int and 0<=raw.get("batch",0)<576, "请核对批次")
    base = raw["base"]
    validate_values(base)
    seed = raw["seed"]
    require(type(seed) is str and 1 <= len(seed) <= 48 and seed.isprintable() and seed.strip(), "请输入 1 至 48 字的方案种子")
    for group in ("locks", "scope"):
        keys = raw[group]
        require(type(keys) is list and len(keys) <= len(KEYS) and all(type(k) is str and k in KEYS for k in keys)
                and len(keys) == len(set(keys)), "锁定或变化范围无效")
    require(raw["strength"] in ("small", "balanced", "wide"), "变化幅度无效")
    if prior:
        for k in set(prior["locks"]) & set(raw["locks"]):
            require(base[k] == prior["values"][k], "保留项已改变，先明确解锁该项")
    return raw


def batch(cfg, count=3):
    """Rank all eligible choices once per seed. Consecutive pages draw without replacement."""
    settings(cfg)
    require(type(count) is int and 1 <= count <= 12, "每轮可选 1–12 项")
    page=cfg.get("batch",0)
    base = cfg["base"]
    active = [k for k in KEYS if k in cfg["scope"] and k not in cfg["locks"]]
    n = len(active)
    if not n:
        require(page==0, "本轮无其他组合，请重新比较")
        return [],0
    low, high = {"small": (1, 1), "balanced": (min(n, 2), min(n, 3)),
                 "wide": (math.ceil(n * .66), n)}[cfg["strength"]]
    pool = []
    scale = 3 + sum(WEIGHT[k] for k in active)*.35
    for values in itertools.product(*(FIELDS[key][1] for key in active)):
        item = dict(base, **dict(zip(active, values)))
        changed = [k for k in active if item[k] != base[k]]
        if low <= len(changed) <= high:
            noise = int(sha([cfg["seed"], item])[:8],16) / 2**32
            pool.append((item,sum(WEIGHT[k] for k in changed),noise*scale))
    total=len(pool)
    require(page*count<total, "本轮已比较完毕，调整范围或更换种子")
    # Pages can be reconstructed on a different client, without a server-side shuffle cursor.
    def score(record):
        item,diff,noise=record
        for other in result:
            diff=min(diff,sum(WEIGHT[k] for k in active if other[k]!=item[k]))
        return diff*.72+noise
    for _ in range(page+1):
        result=[]
        while pool and len(result)<count:
            best=max(pool,key=score)
            pool.remove(best)
            result.append(best[0])
    return result,total


def candidates(cfg, count=3):
    return batch(cfg,count)[0]


def picked_record(answers,cfg,choice,values):
    return dict(**cfg, values=values, index=choice, id=sha([PROFILE, answers, values])[:16],
                changes=[k for k in KEYS if cfg["base"][k] != values[k]],
                components=components(answers["parity"]))


def bounds(item):
    x, y, w, h = (item[k] for k in ("x", "y", "w", "h"))
    if item["angle"] % 180:
        w, h = h, w
    return (x-w/2, y-h/2, x+w/2, y+h/2)


def overlap(a, b):
    return min(a[2], b[2]) > max(a[0], b[0]) and min(a[3], b[3]) > max(a[1], b[1])


def wall_notes(model):
    """Find a readable strip at a solid pier for each direct 250 dimension."""
    g=model["grid"]
    xs=g["x"]
    l,b,r,t=g["outline"]
    slots={
        "south":(b,1,False,[xs[1]/2,(xs[2]+xs[3])/2+125,(xs[4]+xs[5])/2+125]),
        "north":(t,-1,False,[xs[1]-480,xs[1]-525,xs[6]+500]),
        "west":(l,1,True,[5550,5750,11750]),
        "east":(r,-1,True,[5550,5750,11750]),
    }
    notes={}
    boxes=[bounds(f) for f in model["furniture"]]
    for side,(edge,sign,vertical,positions) in slots.items():
        def fits(at):
            lo,hi=sorted([edge,edge+sign*1320])
            rect=(lo,at-95,hi,at+380) if vertical else (at-380,lo,at+95,hi)
            if any(overlap(rect,bbox) for bbox in boxes):
                return False
            for w in model["labels"]:
                normal,along=(w["x"],w["y"]) if vertical else (w["y"],w["x"])
                if w["vertical"]==vertical and abs(normal-edge)<=126 and abs(along-at)<w["width"]/2+100:
                    return False
            return True
        at=next((p for p in positions if fits(p)),None)
        require(at is not None, "墙厚标注缺少可避开家具和门窗的位置")
        notes[side]=at
    return notes


def furnishing(model, answers):
    """Reference points are block centres. These are library slots, not library provenance."""
    items = []
    mode = model["values"]["desks"]
    targets = dict(zip(("综合办公室", "行政办公室", "办公室"), map(int, answers["seats"])))
    for room in model["rooms"]:
        name = room["name"]
        a, b, u, v = room["box"]
        x, y = (a+u)//2, (b+v)//2
        room["label"] = [x, y]
        def put(role, px, py, w, h, angle=0):
            items.append(dict(room=name, role=role, x=px, y=py, w=w, h=h, angle=angle))
        def desk(px, py, angle=0):
            # Facing north at zero degrees. No anisotropic scaling or merged desk/chair.
            dx, dy = [(0,-750), (750,0), (0,750), (-750,0)][angle//90]
            put("办公桌", px, py, 1400, 700, angle)
            put("办公椅", px+dx, py+dy, 500, 500, angle)
        if name in targets:
            n = targets[name]
            room["seats"] = n
            if answers["detail"] == "typical" and name != "综合办公室":
                room["typicalOnly"] = True
                continue
            north = room["row"] == "N"
            # Keep both the approach at the corridor and the cabinet face clear.
            put("文件柜", a+1400 if north else x, b+350 if north else v-350, 1500, 450, 0 if north else 180)
            row = [b+2175, b+3800, b+5425] if north else [b+1400, b+3100, b+4800]
            if mode == "rows":
                for yy in ([b+2400,b+4900] if north else [b+1750,b+4200]):
                    for xx in ([-1800,0,1800] if n>=6 else [-1500,1500]):
                        desk(x+xx, yy)
                room["label"] = [x, b+(3575 if north else 2950)]
            else:
                for yy in row[:n//2]:
                    if mode=="sides":
                        desk(a+950, yy, 90)
                        desk(u-950, yy, 270)
                    else:
                        desk(x-400, yy, 270)
                        desk(x+400, yy, 90)
                if mode=="islands":
                    room["label"] = [x, b+1350 if north else v-1250]
            if n==7:
                desk(x, v-600)
        elif name in ("男卫生间", "女卫生间"):
            for j in range(3):
                put("蹲便器", a+(2*j+1)*(u-a)//6, v-925, 430, 650)
            for j in range(2):
                male=name=="男卫生间"
                put("台盆", u-350 if male else a+350, b+1100+j*930, 600, 450, 270 if male else 90)
            if name=="男卫生间":
                for j in range(3):
                    put("小便器", u-340, b+3225+j*750, 450, 400, 270)
            put("地漏", a+850, b+3200, 150, 150)
            room["label"] = [x, b+3710]
        elif name=="茶水间":
            put("茶水槽", u-450,y+600,1050,600,90)
            put("地漏", u-1125,y+600,150,150)
            put("储物柜", a+350,y,1500,450,90)
            room["label"] = [x,y-900]
        elif name=="门厅":
            put("咨询桌", a+1425,y,1700,750,90)
            put("办公椅", a+650,y,500,500,270)
            put("沙发", u-625,y,1800,850,90)
        elif name=="会议室":
            put("会议桌", x,y+350,8800,1800)
            for j in range(10):
                for sign in (-1,1):
                    put("办公椅", x+(2*j-9)*435,y+350+sign*1325,500,500,180 if sign>0 else 0)
            room["label"] = [x,b+1575]
        elif name in ("接待室","文印室","值班室"):
            desk(x,y+550)
            put("储物柜",u-350, y-100,1500,450,270)
            room["label"] = [x,y-1150]
        elif name in ("业务受理室","洽谈室"):
            if name=="业务受理室":
                for px in (x-1900,x,x+1900):
                    desk(px,y-600)
                    put("办公椅",px,y+150,500,500,180)
            else:
                for px in (x-1600,x+1600):
                    put("洽谈桌",px,y-600,1400,750)
                    for s in (-1,1):
                        put("办公椅",px,y-600+s*800,500,500,180 if s>0 else 0)
            room["label"] = [x,y+1450]
        elif name=="楼梯间":
            room["label"] = [x,v-1200]
    return items


def check_geometry(model):
    """Catch regressions before preview and before exporting a host request."""
    c, g = model["components"], model["grid"]
    arch = model["architecture"]["spec"]
    stair, entry, roof = model["stair"], model["entry"], model["roof"]
    require(2*stair["risers"]*stair["rise"]==c["storey"] and
            (stair["risers"]-1)*stair["going"]==stair["run"] and
            2*stair["flight"]+c["column"][0]+stair["well"]==3600, "梯段与层高或柱间净距不符")
    require(entry["rise"]*12==entry["run"] and -c["outdoor"]==entry["rise"], "坡道与室内外高差不符")
    require(len(arch["openings"])==len(model["labels"]), "门窗编号与原生洞口数量不同")
    for o,mark in zip(arch["openings"],model["labels"]):
        require(0<=o["wall"]<len(arch["walls"]), "门窗缺少对应墙体")
        wall=arch["walls"][o["wall"]]
        a,b=wall["start"],wall["end"]
        vertical=a[0]==b[0]
        target=(a[0],a[1]+o["offset"]) if vertical else (a[0]+o["offset"],a[1])
        require(mark["vertical"]==vertical and target==(mark["x"],mark["y"])
                and all(mark[key]==o[key] for key in ("width","height"))
                and mark["mark"].startswith("C")== (o["kind"]=="window"), "门窗编号、位置或尺寸与宿主不符")
    def face(o):
        return o["mark"],o["x"],o["width"]
    south=[face(o) for o in model["labels"] if o["y"]==g["outerWallCenters"][1] and o["mark"] in ("C2","C6")]
    require(sorted(south)==sorted(face(o) for o in model["facade"] if o["ground"]), "首层开窗和主入口立面不一致")
    require(roof["pipes"]==sorted(set(roof["pipes"])) and len(roof["pipes"])*2==roof["qty"]==8,
            "雨水管位置重合或总数不同")
    for i, wall in enumerate(arch["walls"]):
        start, end = wall["start"], wall["end"]
        length = math.dist(start,end)
        spans = sorted((o["offset"]-o["width"]/2, o["offset"]+o["width"]/2)
                       for o in arch["openings"] if o["wall"]==i)
        require(all(0<=a<b<=length for a,b in spans) and all(b<=d for (_,b),(d,_) in zip(spans,spans[1:])),
                "门窗越界或相交")
    for p in roof["pipes"]:
        for w in model["labels"]+model["facade"]:
            if w["mark"].startswith("C") and not w.get("vertical"):
                require(abs(p-w["x"])>=w["width"]/2+65, "雨水管与窗洞相交")
    for o in model["labels"]+model["facade"]:
        a, size = ("y",c["column"][1]) if o.get("vertical") else ("x",c["column"][0])
        require(all(abs(p-o[a])*2>=o["width"]+size for p in g[a]), "门窗与柱边相交")
    hx, hy, hw, hh = roof["hatch"]
    require(any(g["x"][i]<hx<hx+hw<g["x"][i+1] for i in stair["bays"]) and
            g["y"][2]<hy<hy+hh<g["y"][3], "上人孔未落在楼梯间内")
    for room in model["rooms"]:
        members = [item for item in model["furniture"] if item["room"]==room["name"]]
        a,b,u,v = room["box"]
        for j, part in enumerate(members):
            l,d,r,t = bounds(part)
            require(a+125 <= l < r <= u-125 and b+125 <= d < t <= v-125, room["name"]+"家具越过墙内皮")
            require(not any(overlap((l,d,r,t),bounds(other)) for other in members[:j]),room["name"]+"家具重叠")
            line = v if room["row"]=="S" else b
            for door in model["labels"]:
                if door["mark"] in ("M2","M4") and door["y"]==line and a<door["x"]<u:
                    x,half=door["x"],door["width"]/2
                    reach=half*(2 if door["mark"]=="M2" else 1)+150
                    require(not overlap((l,d,r,t),(x-half,line-reach,x+half,line+reach)),
                            room["name"]+part["role"]+"侵入门扇范围")
        if room.get("seats") and not room.get("typicalOnly"):
            require(sum(item["role"]=="办公桌" for item in members)==room["seats"], "工位不足")
    return True


def brief(model):
    """Small projection for comparison. Never send desktop paths or introduce image-derived dimensions."""
    g, v = model["grid"], model["values"]
    return dict(id=model["id"], values=v, x=g["x"], y=g["y"], rooms=model["rooms"],
                desks=[bounds(p) for p in model["furniture"] if p["role"]=="办公桌"],
                front=model["facade"], hatch=model["roof"]["hatch"], pipes=model["roof"]["pipes"],
                ramp=model["entry"]["side"], area=g["grossM2"])


def image_prompt(model):
    g = model["grid"]
    bays = "、".join(str(b-a) for a,b in zip(g["x"],g["x"][1:]))
    windows = "、".join(f"{w['x']}/{w['width']}" for w in model["facade"])
    side = "西" if model["entry"]["side"]=="west" else "东"
    return (f"五层框架办公楼，南面正投影，平屋顶、浅色墙面、简洁窗框。按米制立面线稿核对，以下数字均为毫米。"
            f"从西向东七跨依次为 {bays}。层高 3600。独立窗中心横坐标/宽度依次为 {windows}。"
            "首层中跨换为居中双扇玻璃门与两侧窗，入口雨棚出挑 3200，"
            f"坡道从{side}侧升至门前。不得增加楼层、改变轴网或由图片估算尺寸。不要画文字和尺寸线。")


def components(parity):
    require(parity in SECTIONS, "先核实任务书，选择单号或双号")
    column, beam, landing, plate = SECTIONS[parity]
    return dict(column=column, beam=beam, landingBeam=landing, slab=plate, landingSlab=plate,
                wall=250, floors=5, storey=3600, outdoor=-450, parapet=1200)


def decision(answers, cfg, choice, prior=None):
    settings(cfg, prior)
    require(type(choice) is int and 0 <= choice <= 3, "请重新选择本轮方案")
    variants = [cfg["base"]] + (candidates(cfg) if choice or cfg.get("batch") else [])
    require(choice < len(variants), "没有这项备选，换一轮再试")
    return picked_record(answers,cfg,choice,variants[choice])


def contract(answers, picked):
    """A single geometry source for the plan, section, elevation, stair and roof."""
    v, c = picked["values"], components(answers["parity"])
    validate_values(v)
    require(answers["seats"] in ("667", "666", "444") and answers["detail"] in ("typical", "full"),
            "请核对工位与绘制范围")
    end, mid, lobby = BAYS[v["grid"]]
    spans = [end, 3600, mid, lobby, mid, 3600, end]
    xs = [0, *itertools.accumulate(spans)]
    ys = [0, 6900, 9900, 17400]
    width, depth = xs[-1], ys[-1]
    cw, ch = c["column"]
    dx, dy = (cw-250)//2, (ch-250)//2
    # Centre lines offset from axes; this keeps the facade flush with exterior column faces.
    left, right, bottom, top = -dx, width+dx, -dy, depth+dy
    south, north = ys[1]+dy, ys[2]-dy
    grid = dict(x=xs, y=ys, outline=[-cw//2, -ch//2, width+cw//2, depth+ch//2],
                outerWallCenters=[left, bottom, right, top], corridor=[south, north],
                grossM2=round((width+cw)*(depth+ch)*5/1e6, 1))
    stair = dict(bays=[1, 5], levels=[0, 7200, 14400], risers=12, rise=150, going=300,
                 run=3300, well=150, flight=(3600-cw-150)//2, platform=2000, underDoor=False,
                 floorHeights=[3600*i for i in range(6)], section=round(xs[5]+(3600-cw-150)/4+cw/2))
    entry = dict(center=width//2, side=v["ramp"], run=5400, rise=450, landing=1500, width=1850,
                 canopy=3200, canopyTop=3100, plinthTop=500, steps=[2, 350])
    rooms, cuts, apertures, labels = [], [], [], []
    def wall(a, b):
        cuts.append(dict(start=list(a), end=list(b), thickness=250, height=3600))
        return len(cuts)-1
    def hole(host, center, size, mark, **meta):
        start = cuts[host]["start"]
        horiz = start[1] == cuts[host]["end"][1]
        offset = center - start[0 if horiz else 1]
        kind = "window" if mark.startswith("C") else "door"
        h = 2700 if mark == "M1" else 1150 if mark == "C5" else 2000 if kind == "window" else 2100
        opening = dict(wall=host, offset=offset, width=size, height=h, kind=kind, **meta)
        if kind == "window":
            opening["sill"] = {"C3":700, "C5":300}.get(mark,900)
        apertures.append(opening)
        labels.append(dict(mark=mark, x=center if horiz else start[0], y=start[1] if horiz else center,
                           width=size, height=h, vertical=not horiz))
    below = wall((left, bottom), (right, bottom))
    above = wall((left, top), (right, top))
    for xx in (left, right):
        endwall = wall((xx, bottom), (xx, top))
        hole(endwall, 3000, 2400, "C2")
        hole(endwall, 8400, 1800, "M3", leaves=[900, 900], side="left" if xx == left else "right")
        hole(endwall, 14250, 2400, "C2")
    # In the narrow bays both wall faces align with the inside of their columns.
    # Keep the actual grid for dimensions and framing, not for the wall centre itself.
    wall_x = [left, xs[1]+dx, xs[2]-dx, xs[3], xs[4], xs[5]+dx, xs[6]-dx, right]
    grid["wallX"]=wall_x
    for xx in wall_x[1:-1]:
        wall((xx, bottom), (xx, south))
    for i in (1,2,5,6):
        wall((wall_x[i], north), (wall_x[i], top))
    cross = v["program"] == "east"
    swaps = v["program"] in ("cross", "east")
    duty = v["program"] in ("swap", "east")
    fronts = ["综合办公室", "值班室" if duty else "茶水间", "洽谈室" if swaps else "业务受理室", "门厅",
              "业务受理室" if swaps else "洽谈室", "茶水间" if duty else "值班室", "行政办公室"]
    # The complete north-side wet core can move as a unit. Never mirror a room label in isolation.
    wc = 4 if cross else 2
    hall = (2, 4) if cross else (3, 5)
    divider = xs[4] if cross else xs[3]
    # A long meeting room spans two bays. Its inside column stays on its boundaries.
    wall((divider, north), (divider, top))
    wall((end//2, north), (end//2, top))
    wm = (xs[wc]+xs[wc+1])//2
    wall((wm, north), (wm, top))
    def room(name, a, b, row):
        if a in xs:
            a=wall_x[xs.index(a)]
        if b in xs:
            b=wall_x[xs.index(b)]
        rooms.append(dict(name=name, box=[a, bottom if row=="S" else north, b, south if row=="S" else top], row=row))
    for i, name in enumerate(fronts):
        room(name, xs[i], xs[i+1], "S")
    for name, a, b in [("接待室", 0, end//2), ("文印室", end//2, end), ("男卫生间", xs[wc], wm),
                       ("女卫生间", wm, xs[wc+1]), ("会议室", xs[hall[0]], xs[hall[1]]),
                       ("办公室", xs[6], width)]:
        room(name, a, b, "N")
    for i in stair["bays"]:
        room("楼梯间", xs[i], xs[i+1], "N")
    for a, b, doors in [(left, xs[3], [(end-1100, -1), (end+1200, 1), (xs[2]+1200, 1), (xs[3]-1200, -1)]),
                         (xs[4], right, [(xs[4]+1200, 1), (xs[5]+1800, 1), (xs[6]+1200, 1)])]:
        k = wall((a, south), (b, south))
        for center, hinge in doors:
            hole(k, center, 1000, "M2", side="right", hinge="end" if hinge<0 else "start")
    k = wall((left, north), (end, north))
    for center in (end//2-1100, end//2+1100):
        hole(k, center, 1000, "M2", side="left", hinge="start" if center>end//2 else "end")
    k = wall((xs[2], north), (xs[5], north))
    for center in (xs[wc]+1100, xs[wc+1]-1100):
        hole(k, center, 1000, "M2", side="left", hinge="start" if center<wm else "end")
    for center in (xs[hall[0]]+1500, xs[hall[1]]-1500):
        hole(k, center, 1600, "M4", leaves=[800,800], side="left")
    k = wall((xs[6], north), (right, north))
    hole(k, width-end//2, 1000, "M2", side="left", hinge="start")
    center = entry["center"]
    hole(below, center, 2400, "M1", leaves=[1200,1200], side="right")
    for sign in (-1, 1):
        hole(below, center+sign*1950, 1500, "C3")
    facade = []
    for i, span in enumerate(spans):
        a = xs[i]
        positions = [a+1800] if i in stair["bays"] else [a+span//4, a+3*span//4]
        if i in (2,4):
            positions = [a+span//2-1800,a+span//2+1800]
        wide = i in {"classic": (2,4), "regular": (), "ends": (0,6)}[v["windows"]]
        for xx in positions:
            ww = 2700 if wide else 2400
            mark = "C6" if wide else "C2"
            if i != 3:
                hole(below, xx, ww, mark)
            facade.append(dict(x=xx, width=ww, mark=mark, ground=i!=3))
        if i==6:
            hole(above, width-end//2-100, 5700, "C8")
        elif i in stair["bays"]:
            hole(above, a+1800, 2400, "C5")
        else:
            size, mark = (2100, "C4") if i==wc else (3000, "C7") if hall[0]<=i<hall[1] else (2400,"C2")
            if i==0:
                positions=[1950,span-1950]
            elif mark=="C7" and i in (2,4) and span>=7500:
                # Leave room at the downpipe, and keep the measured pair of north windows.
                midline=a+span//2
                positions=([midline-1700,midline+1850] if i==4
                           else [midline-1850,midline+1700])
            for xx in positions:
                hole(above, xx, size, mark)
    # Between paired windows, including the layers above the entrance.
    pipes = [350 if v["windows"]=="ends" else 400, (xs[2]+xs[3])//2-50, (xs[4]+xs[5])//2+50,
             width-(350 if v["windows"]=="ends" else 400)]
    bay = stair["bays"][0 if v["hatch"]=="west" else 1]
    roof = dict(pipes=pipes, qty=len(pipes)*2, size=100, pitch=2, gutter=400, gutterPitch=1,
                hatch=[xs[bay]+700, ys[2]+600, 900, 900], parapet=250, ridge=18530)
    structural = dict(columns=[dict(x=x, y=y, b=cw, h=ch) for x in xs for y in ys],
                      beams=[dict(start=[a,y], end=[b,y], b=c["beam"][0], h=c["beam"][1])
                             for y in ys for a,b in zip(xs,xs[1:])]+
                            [dict(start=[x,a], end=[x,b], b=c["beam"][0], h=c["beam"][1])
                             for x in xs for a,b in zip(ys,ys[1:])])
    result = dict(format="plotnib/course-plan/1", id=picked["id"], values=v, components=c, grid=grid, stair=stair,
                  entry=entry, roof=roof, rooms=rooms, facade=facade, labels=labels,
                  architecture=dict(mode="strict", discipline="architecture", spec=dict(walls=cuts, openings=apertures)),
                  structure=dict(mode="strict", discipline="structure", spec=structural),
                  sheets=[dict(no=f"{i:02}", name=n, scale=f"1:{s}", tasks=TASKS[f"{i:02}"])
                          for i,(n,s) in enumerate(zip(SHEETS,SCALES),1)],
                  common=COMMON, manual=answers["memo"], safety=SAFETY)
    result["furniture"] = furnishing(result, answers)
    grid["wallNotes"]=wall_notes(result)
    check_geometry(result)
    return result
