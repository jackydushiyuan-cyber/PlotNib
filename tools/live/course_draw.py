"""Side-effect-free geometry for a new five-sheet AutoCAD teaching draft.

A typed data stream, never AutoLISP or script text. The matching AutoCAD command
decides the destination locally. Native T30 source requests are separate.
"""
from __future__ import annotations

import math
import re


TITLE = ("COURSE","COLLEGE","MAJOR","PROJECT","STRUCTURE","FIRE_RATING","STUDENT","STUDENT_ID",
         "SHEET_NAME","TEACHER","YEAR","SHEET_NO","TERM","SIZE","SCALE")
IDENTITY = {"COURSE": "房屋建筑学课程设计", "COLLEGE": "", "MAJOR": "", "PROJECT": "五层行政服务办公楼设计",
            "STUDENT": "", "STUDENT_ID": "", "TEACHER": "", "YEAR": "", "TERM": ""}


class Sheet:
    def __init__(self, info):
        self.info = info
        self.s = int(info["scale"].split(":")[1])
        self.entities, self.defs, self.used = [], {}, set()
        self.model = self.entities

    def add(self, kind, layer, p, text=""):
        params = [round(n,3) for n in p]
        if kind in ("L","P") and len(p)==4:
            if params[:2]==params[2:]:
                return
            key = (layer, tuple(sorted((tuple(params[:2]),tuple(params[2:])))))
            if self.model is self.entities:
                if key in self.used:
                    return
                self.used.add(key)
        self.model.append(dict(k=kind, layer=layer, p=params, text=text))

    def line(self, layer, *pts):
        self.add("L",layer,pts)

    def rect(self, layer, x,y,r,t):
        self.add("P",layer,[x,y,r,y,r,t,x,t])

    def fill(self, layer, x,y,r,t):
        self.add("F",layer,[x,y,r,t])

    def txt(self, x,y,t,h=2.6,angle=0,layer="文字"):
        self.add("T",layer,[x,y,h*self.s,angle],t)

    def arrow(self, layer, x,y,r,t,scale=1):
        self.line(layer,x,y,r,t)
        a = math.atan2(t-y,r-x)
        n = min(2.6*self.s*scale,math.dist((x,y),(r,t))*.33)
        self.line(layer,r-n*math.cos(a-.34),t-n*math.sin(a-.34),r,t,
                  r-n*math.cos(a+.34),t-n*math.sin(a+.34))

    def dim(self, a,b,y,off,vertical=False,formula="",other=None,move=0):
        if a==b:
            return
        y2 = y if other is None else other
        points = [y,a,y2,b] if vertical else [a,y,b,y2]
        self.add("D","尺寸",[*points,off,int(vertical),move],formula)

    def chain(self, vals, y, off, vertical=False):
        seq = sorted(set(vals))
        for i, (a,b) in enumerate(zip(seq,seq[1:])):
            # Shift only text, with short end segments directed outwards.
            shift = 0
            if b-a < self.s*6:
                shift = (-1 if i==0 else 1) * ((b-a)/2+4*self.s)
            self.dim(a,b,y,off,vertical,move=shift)

    def tag(self, x,y,name):
        r = 4*self.s
        self.add("C","尺寸",[x,y,r])
        self.txt(x,y,name,3,layer="尺寸")

    def level(self, x,y,val=None,side=1):
        v = y if val is None else val
        s = self.s
        self.line("尺寸",x-2*s,y+2*s,x,y,x+2*s,y+2*s)
        self.line("尺寸",x-side*2*s,y+2*s,x+side*13*s,y+2*s)
        self.txt(x+side*6*s,y+3.9*s,("±0.000" if v==0 else f"{v/1000:.3f}"),2.5)

    def index(self, x,y,detail=False):
        r=self.s*(7 if detail else 5)
        self.add("C","尺寸",[x,y,r])
        self.line("尺寸",x-r,y,x+r,y)
        self.txt(x,y+r*.43,"1",3)
        self.txt(x,y-r*.43,"01,02" if detail else "04",2.6)

    def block(self, name, layer, x,y,recipe, angle=0):
        if name not in self.defs:
            parent = self.model
            self.defs[name]=self.model=[]
            recipe()
            self.model = parent
        self.add("B",layer,[x,y,angle],name)

    def title(self, cx,cy,identity):
        s, info = self.s, self.info
        x,y = cx-297*s,cy-210*s
        self.rect("图框",x,y,x+594*s,y+420*s)
        self.rect("图框",x+20*s,y+10*s,x+584*s,y+410*s)
        values = dict(IDENTITY, **identity)
        values.update(STRUCTURE="框架结构", FIRE_RATING="耐火等级二级", SHEET_NAME=info["name"],
                      SHEET_NO="建施-"+info["no"],SIZE="A2", SCALE=info["scale"])
        def title():
            for yy in (8,16,24,36,48):
                self.line("0",0,yy*s,180*s,yy*s)
            for xx in (0,112):
                self.line("0",xx*s,0,xx*s,48*s)
            self.line("0",148*s,24*s,148*s,48*s)
            for xx in (18,56,74,132):
                self.line("0",xx*s,0,xx*s,24*s)
            def att(key,a,b,height=3):
                text=values[key]
                # Leave a margin even when an optional field uses full-width Chinese glyphs.
                available={56:106,130:32,164:28,37:34,93:34,156:44}[a]
                units=sum(.62 if ord(k)<128 else 1 for k in text)
                cap=available/max(1,units*.84)
                if cap<2.3:
                    raise ValueError("图签字段过长，请缩短 "+key)
                self.add("V","0",[a*s,b*s,min(height,cap)*s,0],key+"|"+text)
            for yy,keys in ((42,("COURSE","COLLEGE","MAJOR")),(30,("PROJECT","STRUCTURE","FIRE_RATING"))):
                for xx,k in zip((56,130,164),keys):
                    att(k,xx,yy,3.6 if xx==56 else 2.8)
            for yy,labels,keys in [(20,("姓名","学号","图名"),("STUDENT","STUDENT_ID","SHEET_NAME")),
                                   (12,("指导","学年","图号"),("TEACHER","YEAR","SHEET_NO")),
                                   (4,("学期","图幅","比例"),("TERM","SIZE","SCALE"))]:
                for xx,k in zip((9,65,122),labels):
                    self.txt(xx*s,yy*s,k,2.8,layer="0")
                for xx,k in zip((37,93,156),keys):
                    att(k,xx,yy,2.8)
        self.block("图签-A2-"+str(s),"图框",x+404*s,y+10*s,title)
        tx,ty = cx-30*s,y+43*s
        self.txt(tx,ty,info["name"],5)
        self.line("粗轮廓",tx-26*s,ty-4*s,tx+26*s,ty-4*s)
        self.txt(tx+37*s,ty,info["scale"],3)
        if info["no"]=="04":
            self.index(tx-38*s,ty,True)

    def publish(self):
        return dict(no=self.info["no"], scale=self.s, entities=self.entities,
                    blocks=[dict(name=k,parts=v) for k,v in self.defs.items()])


def plan_window(s,x,y,w,mark,angle=0):
    def recipe():
        for d in (-125,-40,40,125):
            s.line("0",-w/2,d,w/2,d)
        for a in (-w/2,w/2):
            s.line("0",a,-125,a,125)
        n = 4 if w>=3000 else 3 if w>=2100 else 2
        for j in range(1,n):
            u = -w/2+j*w/n
            s.line("0",u,-40,u,40)
    s.block(f"平面窗-{mark}-{w}","门窗",x,y,recipe,angle)


def door(s,x,y,w,tag,side,hinge="both",angle=0):
    def recipe():
        sign = 1 if side=="left" else -1
        for a in ([-1,1] if hinge=="both" else [-1] if hinge=="start" else [1]):
            r = w/2 if hinge=="both" else w
            xx=a*w/2
            s.line("0",xx,-125,xx,125)
            s.line("0",xx,0,xx,r*sign)
            first = {(1,1):90,(1,-1):180,(-1,1):0,(-1,-1):270}[a,sign]
            s.add("A","0",[xx,0,r,first,first+90])
        if hinge!="both":
            s.line("0",-xx,-125,-xx,125)
    s.block(f"平面门-{tag}-{w}-{side}-{hinge}","门窗",x,y,recipe,angle)


def column(s,x,y,c):
    w,h=c["column"]
    s.block(f"框架柱{w}x{h}","柱",x,y,lambda:s.fill("0",-w/2,-h/2,w/2,h/2))


def item(s,p):
    """Each slot gets an editable block. A real office library may replace both work-seat roles."""
    w,h,role = p["w"],p["h"],p["role"]
    a,b = w/2,h/2
    wet = role in ("蹲便器","台盆","小便器","地漏","茶水槽")
    def recipe():
        if role=="地漏":
            s.rect("0",-a,-b,a,b)
            s.line("0",-a,-b,a,b)
            s.line("0",-a,b,a,-b)
        elif role=="蹲便器":
            s.add("P","0",[-a,-b+60,-a,b-60,-a+60,b,a-60,b,a,b-60,a,-b+60,a-60,-b,-a+60,-b])
            s.line("0",-103,-b+135,-103,b-135)
            s.line("0",103,-b+135,103,b-135)
            s.add("A","0",[0,b-135,103,0,180])
            s.add("A","0",[0,-b+135,103,180,360])
            s.add("C","0",[0,b-145,49])
            for sign in (-1,1):
                for n in range(-3,4):
                    s.line("0",sign*145,n*50,sign*190,n*50)
        elif wet:
            s.rect("0",-a,-b,a,b)
            s.rect("0",-a+55,-b+50,a-55,b-95)
            s.add("C","0",[0,0,22])
            s.line("0",0,b-32,0,b-125)
            if role=="茶水槽":
                s.line("0",a*.37,b-95,a*.37,-b+50)
        elif role=="办公椅":
            s.rect("0",-a+28,-b+42,a-28,b)
            s.rect("0",-a,-b,a,-b+42)
            for sign in (-1,1):
                s.line("0",sign*a,-b+42,sign*a,b-90)
        else:
            s.rect("0",-a,-b,a,b)
            if role in ("文件柜","储物柜"):
                s.line("0",0,-b,0,b)
                s.line("0",-a,b-38,a,b-38)
            elif role=="沙发":
                s.line("0",-a+125,b-130,a-125,b-130)
                s.line("0",0,-b,0,b-130)
                for sign in (-1,1):
                    s.line("0",sign*(a-125),-b,sign*(a-125),b)
            elif role in ("办公桌","咨询桌"):
                s.line("0",-a+50,b-55,a-50,b-55)
    s.block("示意-"+role,"洁具" if wet else "家具",p["x"],p["y"],recipe,p["angle"])


def ticks(s,coords,top,bottom,horizontal,labels):
    for i,xx in enumerate(coords):
        if horizontal:
            s.line("轴线",xx,bottom+400,xx,top-400)
            for y in (top,bottom):
                s.tag(xx,y,labels[i])
        else:
            s.line("轴线",bottom+400,xx,top-400,xx)
            for x in (top,bottom):
                s.tag(x,xx,labels[i])


def outline(s,m,roof=False):
    g = m["grid"]
    xs,ys=g["x"],g["y"]
    a,b,x,y=g["outline"]
    south = -4300 if roof else -7850
    ticks(s,xs,y+4250,south,True,[str(i+1) for i in range(len(xs))])
    ticks(s,ys,x+4400,a-4400,False,"ABCD")
    for edge,sign,vertical in [(b,-1,False),(y,1,False),(a,-1,True),(x,1,True)]:
        start,end = (b,y) if vertical else (a,x)
        baseline = edge + sign*(4600 if not roof and edge==b else 1100)
        vals=[start,end]
        if roof:
            t=m["roof"]["parapet"]
            g1=t+m["roof"]["gutter"]
            vals.extend([b+t,b+g1,(b+y)/2,y-g1,y-t] if vertical else m["roof"]["pipes"])
        else:
            for o in m["labels"]:
                if o["vertical"] != vertical or abs((o["x"] if vertical else o["y"])-edge)>126:
                    continue
                u = o["y"] if vertical else o["x"]
                vals.extend([u-o["width"]/2,u+o["width"]/2])
        if roof and vertical:
            seq=sorted(set(vals))
            for n,(p,q) in enumerate(zip(seq,seq[1:])):
                shift={0:-540,1:620,4:-620,5:540}.get(n,0)
                s.dim(p,q,edge,baseline,True,move=shift)
        else:
            s.chain(vals,edge,baseline,vertical)
        s.chain(ys if vertical else xs,edge,baseline+sign*950,vertical)
        s.dim(start,end,edge,baseline+sign*1900,vertical)
        side = ("west" if edge==a else "east") if vertical else ("south" if edge==b else "north")
        at=(4200 if vertical else 5100) if roof else g["wallNotes"][side]
        s.dim(edge,edge-sign*250,at,at,not vertical,move=-sign*830)


def flight(s,m,a,axis,level=0,detail=False):
    c,t = m["components"],m["stair"]
    f = t["flight"]
    left = a+c["column"][0]/2
    bottom = axis+c["column"][1]/2
    start = bottom+t["platform"]
    mid = left+f
    end = start+t["run"]
    right = mid+t["well"]+f
    for j in range(12):
        yy=start+j*t["going"]
        if level==0:
            if j<=4:
                s.line("细部",left,yy,mid,yy)
            elif j==5:
                s.line("细部",left+.5*f,yy,mid,yy)
            elif j==6:
                continue
        else:
            s.line("细部",left,yy,mid,yy)
            s.line("细部",mid+t["well"],yy,right,yy)
    if level==0:
        cut=start+1200
        x0=left+f*.55
        s.line("细部",left,cut,x0-80,cut+278,x0-42,cut+355,x0+38,cut+235,x0+78,cut+330,mid,cut+550)
        s.line("轮廓",mid,start,mid,cut+550)
        s.line("轮廓",mid-55,start,mid-55,cut+530)
    else:
        for d in (0,55):
            s.line("轮廓",mid-d,start,mid-d,end,mid+t["well"]+d,end,mid+t["well"]+d,start)
    # Both edges meet the cheek wall. No separate railing across the ground-floor landing.
    for xx in (left,right):
        if level or xx==left:
            stop = end if level else start+1200
            s.line("轮廓",xx,start,xx,stop)
            # Side-wall inside faces coincide with the outer stair edges.
    def direction(x,label):
        startY = start-465
        s.add("C","细部",[x,startY,60])
        s.arrow("细部",x,startY+60,x,start+(1050 if not level else 2400),.85)
        s.txt(x,startY-245,label,3.4)
    if level==0:
        direction(left+f/2,"上")
    else:
        x0,x1=left+f/2,right-f/2
        head=start-465
        s.add("C","细部",[x1,head,60])
        s.txt(x1,head-245,"下",3.4)
        s.line("细部",x1,head+60,x1,end+440,x0,end+440)
        s.arrow("细部",x0,end+440,x0,start+(1850 if level==1 else 340),.85)
        if level==1:
            direction(x0,"上")
            for lift in [0,115]:
                s.line("细部",left,start+1150+lift,mid,start+1650+lift)
    if detail:
        s.dim(start,end,right,right+1500,True,"11×300=<>")
        s.chain([bottom,start,end,axis+7500-c["column"][1]/2],left,left-1150,True)
        s.chain([left,mid,mid+150,right],start,bottom-750)
        s.level(a+2660,bottom+270,t["levels"][level])
        if level:
            s.level(a+2600,end+530,t["levels"][level]-1800)


def subtract(start, end, cuts):
    cursor = start
    for a,b in sorted(cuts):
        if b <= cursor or a >= end:
            continue
        if cursor < a:
            yield cursor, min(a,end)
        cursor = max(cursor,b)
    if end>cursor:
        yield cursor,end


def wall_segments(s,m):
    arch = m["architecture"]["spec"]
    cw,ch = m["components"]["column"]
    for i,w in enumerate(arch["walls"]):
        vertical = w["start"][0]==w["end"][0]
        j = int(vertical)
        a,b = w["start"][j],w["end"][j]
        axis = w["start"][1-j]
        def point(q,d):
            return (axis+d,q) if vertical else (q,axis+d)
        gaps = [(a+o["offset"]-o["width"]/2,a+o["offset"]+o["width"]/2)
                for o in arch["openings"] if o["wall"]==i]
        for col in m["structure"]["spec"]["columns"]:
            q,z = (col["y"],col["x"]) if vertical else (col["x"],col["y"])
            if abs(z-axis) <= (cw if vertical else ch)/2:
                r = (ch if vertical else cw)/2
                gaps.append((q-r,q+r))
        joint = {-125:[],125:[]}
        for other in arch["walls"]:
            p,r = other["start"],other["end"]
            if p[j]!=r[j] or not (a<=p[j]<=b and p[1-j]<=axis<=r[1-j]):
                continue
            t = p[j]
            if t==a or t==b:
                gaps.append((t-125,t+125))
            else:
                if p[1-j]<axis:
                    joint[-125].append((t-125,t+125))
                if r[1-j]>axis:
                    joint[125].append((t-125,t+125))
        for l,h in subtract(a,b,gaps):
            # Both sides of one isolated pier form one editable closed polyline.
            if not any(l<end and start<h for segs in joint.values() for start,end in segs):
                s.add("P","墙体",[*point(l,-125),*point(h,-125),*point(h,125),*point(l,125)])
            else:
                for d in (-125,125):
                    for u,v in subtract(l,h,joint[d]):
                        s.line("墙体",*point(u,d),*point(v,d))


def ground(s,m):
    grid,c = m["grid"],m["components"]
    xs,ys = grid["x"],grid["y"]
    l,b,r,t = grid["outline"]
    outline(s,m)
    wall_segments(s,m)
    for col in m["structure"]["spec"]["columns"]:
        column(s,col["x"],col["y"],c)
    for o,h in zip(m["labels"],m["architecture"]["spec"]["openings"]):
        x,y,w,mark = o["x"],o["y"],o["width"],o["mark"]
        ang = 90 if o["vertical"] else 0
        if mark.startswith("C"):
            plan_window(s,x,y,w,mark,ang)
        else:
            door(s,x,y,w,mark,h["side"],h.get("hinge","both"),ang)
        if not ang:
            offset = 485 if y<0 or y==grid["corridor"][0] else -485
            if mark=="M2" or mark=="M4":
                offset=490 if y==grid["corridor"][0] else -490
            if mark in ("C4","C8"):
                offset=-300
            s.txt(x-1200 if mark=="C8" else x,y+offset,mark,2.45)
        else:
            s.txt(x+(475 if x<0 else -475),y,mark,2.45,90)
    for i in m["stair"]["bays"]:
        flight(s,m,xs[i],ys[2])
    for room in m["rooms"]:
        name=room["name"]
        a,y,u,v=room["box"]
        s.txt(*room["label"],name,3.2)
        if name in ("男卫生间","女卫生间"):
            s.txt((a+u)/2,y+1710,"前室",2.8)
            for offset in (2680,2760):
                s.line("细部",a+125,y+offset,(a+u)/2-550,y+offset)
                s.line("细部",(a+u)/2+550,y+offset,u-125,y+offset)
            for sign in (-1,1):
                k=(a+u)/2+550*sign
                s.line("细部",k,y+2680,k,y+2760)
            size=(u-a-250)/3
            for j in range(3):
                x=a+125+j*size
                if j:
                    s.line("细部",x,v-2200,x,v-125)
                s.line("细部",x,v-2200,x+(size-700)/2,v-2200)
                s.line("细部",x+(size+700)/2,v-2200,x+size,v-2200)
                door(s,x+size/2,v-2200,700,"M6","left","start")
            s.txt((a+u)/2,v-2650,"M6 700",2.3)
    for a in m["furniture"]:
        item(s,a)
    s.txt(22200,8400,"内 廊",3.5)
    s.level(22800,1800,0)
    # Reserve an open window bay opposite the ramp. Never park a spot level in the slope.
    clear=m["facade"][-4 if m["entry"]["side"]=="west" else 3]
    s.level(clear["x"]-550,-2150,c["outdoor"])
    s.dim(l,l+c["column"][0],ys[1]-c["column"][1]/2,ys[1]-1300,move=-750)
    s.dim(ys[1]-c["column"][1]/2,ys[1]+c["column"][1]/2,l,l-520,True)
    s.dim(grid["wallX"][1]-125,grid["wallX"][1]+125,5200,5200,move=850)
    for mark in ("M2","M4"):
        opening=next(o for o in m["labels"] if o["mark"]==mark)
        xx,yy,half=opening["x"],opening["y"],opening["width"]/2
        s.dim(xx-half,xx+half,yy,yy+(975 if mark=="M2" else -1340))
    # Apron returns are interrupted only where actual landings meet the wall.
    e=m["entry"]
    x=e["center"]
    y=b-e["canopy"]
    direction=1 if e["side"]=="east" else -1
    near=x+direction*3100
    toe=near+direction*e["run"]
    far=toe+direction*e["landing"]
    for sign in (-1,1):
        k=x+sign*3100
        s.line("轮廓",k,b,k,y)
    s.line("轮廓",x-3100,y,x+3100,y)
    s.line("轮廓",x-3100,y,x-3100,y-700,x+3100,y-700,x+3100,y)
    s.line("细部",x-3100,y-350,x+3100,y-350)
    s.dim(y-700,y,x-direction*3100,x-direction*(3540 if xs[4]-x==3900 else 3920)+195,True,"2×350=<>",move=1160)
    s.line("细部",near,y,far,y,far,y+1850,near,y+1850)
    s.line("细部",toe,y,toe,y+1850)
    s.arrow("细部",toe-direction*240,y+925,near+direction*260,y+925)
    s.txt((near+toe)/2,y+1340,"坡道 1:12",2.7)
    s.txt(near+direction*580,y+500,"上",2.5)
    s.dim(y,y+1850,far,far+direction*600,True)
    s.chain([near,toe,far],y,y-700)
    s.line("投影",x-3250,b,x-3250,y+120,x+3250,y+120,x+3250,b)
    s.line("尺寸",x-direction*3250,y+2180,x-direction*4520,y+1640,x-direction*5950,y+1640)
    s.txt(x-direction*5235,y+1850,"雨棚投影",2.3)
    s.line("细部",x-3100,b-800,l-800,b-800,l-800,6900)
    s.line("细部",l-800,9900,l-800,t+800,r+800,t+800,r+800,9900)
    s.line("细部",r+800,6900,r+800,b-800,x+3100,b-800)
    for xx,sign in [(l,-1),(r,1)]:
        s.line("轮廓",xx,6900,xx+sign*1500,6900,xx+sign*1500,9900,xx,9900)
        for distance in (900,1200):
            s.line("细部",xx+sign*distance,6900,xx+sign*distance,9900)
        s.dim(xx+sign*900,xx+sign*1500,6900,5120,False,"2×300=<>",move=1400*sign)
        s.arrow("细部",xx+sign*1780,8400,xx+sign*390,8400,.65)
        s.txt(xx+sign*675,8750,"上",2.35)
    s.dim(b-800,b,3200,3200,True)
    s.txt(4050,b-400,"散水",2.45)
    cut=m["stair"]["section"]
    for yy,d in [(b-1500,1),(t+900,-1)]:
        s.line("粗轮廓",cut-450,yy,cut,yy,cut,yy+d*520)
        s.txt(cut-650,yy,"1",3.5)
    s.index(xs[6]-950,ys[2]+2750)
    s.line("尺寸",xs[6]-950,ys[2]+2250,xs[6]-950,ys[2]+1350)
    for p in m["roof"]["pipes"]:
        for q in (b-90,t+90):
            s.add("C","细部",[p,q,65])
    def north():
        s.add("C","0",[0,0,700])
        s.add("P","0",[0,700,-550,-400,0,-200,550,-400])
    s.block("示意-指北针","尺寸",47600,20500,north)
    s.txt(47600,21600,"北",3.5)


def detail(s,m):
    c=m["components"]
    for j,a in enumerate((-8100,0,8100)):
        dx=(c["column"][0]-250)/2
        for xx in (a,a+3600):
            s.line("轴线",xx,-2175,xx,9125)
            for yy in (0,7500):
                column(s,xx,yy,c)
            w=xx+(dx if xx==a else -dx)
            s.rect("墙体",w-125,c["column"][1]/2,w+125,7500-c["column"][1]/2)
            s.tag(xx,-2400,"6" if xx==a else "7")
        for y,mark in [(0,"C"),(7500,"D")]:
            s.line("轴线",a-2000,y,a+5700,y)
            s.tag(a-2200,y,mark)
        y=7500+c["column"][1]/2-125
        for x,r in ((a+c["column"][0]/2,a+600),(a+3000,a+3600-c["column"][0]/2)):
            s.rect("墙体",x,y-125,r,y+125)
        mark = "C5" if j<2 else "C2"
        plan_window(s,a+1800,y,2400,mark)
        s.txt(a+1800,y-350,mark)
        flight(s,m,a,0,j,True)
        s.dim(a,a+3600,0,-1330)
        s.dim(a-c["column"][0]/2,a+3600+c["column"][0]/2,0,-1830)
        s.dim(0,7500,a,a-1520,True)
        s.dim(a+dx-125,a+dx+125,4250,4250,move=-395)
        s.chain([a,a+600,a+3000,a+3600],y+125,8425)
        s.dim(a,a+3600,y+125,8960)
        s.dim(a-c["column"][0]/2,a+3600+c["column"][0]/2,y+125,9490)
        s.txt(a+1800,-3100,["首层楼梯平面图","标准层楼梯平面图","顶层楼梯平面图"][j],3.6)


def section(s,m):
    c,g=m["components"],m["grid"]
    l,r=g["outline"][1],g["outline"][3]
    base = g["y"][2]+c["column"][1]/2+m["stair"]["platform"]
    end=base+3300
    roof=18000
    s.line("粗轮廓",l-5450,-450,l-3900,-450)
    s.line("粗轮廓",r,-450,r+2350,-450)
    s.line("轮廓",l-3900,-450,l-3900,-300,l-3550,-300,l-3550,-150,l-3200,-150,l-3200,0,l,0)
    s.line("轮廓",l-3200,0,l-3200,900,l,900)
    s.rect("粗轮廓",l-3200,2980,l,3100)
    s.dim(l-3200,l,3100,3825)
    s.level(l-1150,3100)
    s.level(l-4850,-450)
    s.line("细部",l-3900,-590,r+1350,-590)
    for x in range(round(l)-3660,round(r)+650,830):
        for d in (0,100,200):
            s.line("细部",x+d,-650,x+d+225,-875)
    for j in range(6):
        z=j*3600
        if 0<j<5:
            s.fill("实填",l,z-c["slab"],base,z)
        else:
            s.fill("实填",l,z-c["slab"],r,z)
        for axis in g["y"]:
            a=max(l,min(axis-c["beam"][0]/2,r-c["beam"][0]))
            if axis==0:
                a=l
            if axis==17400:
                a=r-c["beam"][0]
            if j and (j==5 or axis<base):
                s.fill("实填",a,z-c["beam"][1],a+c["beam"][0],z-c["slab"])
        if j<5:
            s.level(4460,z)
        else:
            s.line("尺寸",l,z,l-850,z)
            s.level(l-850,z,side=-1)
        if j==5:
            break
        s.txt(3600,z+1510,"值班室" if j==0 and m["values"]["program"] not in ("swap","east") else
              "茶水间" if j==0 else "办公室",3.3)
        s.txt(8400,z+1420,"内廊",2.8)
        s.fill("实填",g["corridor"][0]-125,z,g["corridor"][0]+125,z+3600-c["beam"][1])
        for xx in (l,r-250):
            # C5 is below the intermediate landing. The top storey has C2.
            below=xx!=l and j<4
            sill,head=(300,1450) if below else (900,2900)
            s.rect("墙体",xx,z,xx+250,z+sill)
            for k in (0,83,167,250):
                s.line("门窗",xx+k,z+sill,xx+k,z+head)
            top=z+3600-c["beam"][1] if not below else z+3600
            if top>z+head:
                s.rect("墙体",xx,z+head,xx+250,top)
        s.dim(z,z+3600,r,r+3400,True)
        s.chain([z,z+900,z+2900,z+3600],l,l-5850,True)
        if j==4:
            continue
        mid=z+1800
        s.fill("实填",end,mid-c["landingSlab"],r-250,mid)
        s.fill("实填",end,mid-c["landingBeam"][1],end+c["landingBeam"][0],mid-c["landingSlab"])
        s.level(end+335,mid)
        s.line("细部",end,mid+900,end,mid+1050)
        if j:
            s.line("细部",base,z+900,base,z+1050)
        if j==0:
            s.dim(base,end,0,-1350,False,"11×300=<>")
        for sign,start,from_z in [(1,base,z),(-1,end,mid)]:
            pts=[start,from_z]
            for i in range(12):
                p=start+sign*i*300
                yy=from_z+(i+1)*150
                pts.extend([p,yy])
                if i<11:
                    pts.extend([p+sign*300,yy])
            s.line("轮廓",*pts)
            s.line("轮廓",start,from_z,start+sign*3300,from_z+1650)
            s.line("细部",start,from_z+1050,start+sign*3300,from_z+2700)
            for i in (0,4,8,11):
                xx=start+sign*i*300
                yy=from_z+150*(i+1)
                s.line("细部",xx,yy,xx,yy+900)
            s.dim(from_z,from_z+1800,r,r+1750,True)
    for x in (l,r-250):
        s.fill("实填",x,roof,x+250,19200)
        s.rect("轮廓",x-30,19200,x+280,19270)
    rf=m["roof"]
    span=(r-l)/2-rf["parapet"]-rf["gutter"]
    edge=rf["ridge"]-span*rf["pitch"]/100
    s.line("轮廓",8700-span,edge,8700,rf["ridge"],8700+span,edge)
    for xx,sign in ((l+rf["parapet"],1),(r-rf["parapet"],-1)):
        x2=xx+sign*rf["gutter"]
        s.line("轮廓",xx,edge-100,x2,edge-100,x2,edge)
    s.level(8700,rf["ridge"])
    s.level(r,19200)
    s.dim(-450,19200,r,r+4450,True)
    for axis,label in zip(g["y"],"ABCD"):
        s.line("轴线",axis,-3800,axis,20000)
        s.tag(axis,-4200,label)
    s.chain(g["y"],0,-2180)
    s.dim(l,r,0,-3140)
    s.index(base-1700,1050)
    s.line("尺寸",base-1200,1050,base,1050)
    s.txt(3000,18950,"2%")
    s.txt(14300,18950,"2%")


def elevation(s,m):
    g, e = m["grid"], m["entry"]
    left,_,right,_=g["outline"]
    h = 19200
    s.line("粗轮廓",left-2200,-450,right+2200,-450)
    s.line("粗轮廓",left,-450,left,h,right,h,right,-450)
    s.line("轮廓",left,h-100,right,h-100)
    x=e["center"]
    direction = 1 if e["side"]=="east" else -1
    near=x+direction*3100
    toe=near+direction*e["run"]
    s.line("轮廓",left,e["plinthTop"],x-3100,e["plinthTop"])
    s.line("轮廓",x+3100,e["plinthTop"],right,e["plinthTop"])
    s.line("轮廓",near,0,toe,-450)
    for z in (0,-150,-300):
        s.line("轮廓",x-3100,z,x+3100,z)
    s.line("轮廓",x-3100,0,x-3100,-450)
    s.line("轮廓",x+3100,0,x+3100,-450)
    for p in m["roof"]["pipes"]:
        for d in (-65,65):
            s.line("细部",p+d,-250,p+d,18180)
    def window(w,hh):
        a=w/2
        s.rect("0",-a,0,a,hh)
        s.rect("0",-a+65,65,a-65,hh-65)
        s.line("0",-a+65,hh-440,a-65,hh-440)
        for xx in (-w/4,w/4):
            s.line("0",xx,65,xx,hh-440)
        s.line("0",0,65,0,hh-65)
        for sign in (-1,1):
            s.arrow("0",sign*w*.45,hh*.39,sign*w*.30,hh*.39,.75)
    for floor in range(5):
        z=floor*3600
        for o in m["facade"]:
            if not floor and not o["ground"]:
                continue
            w=o["width"]
            s.block(f"立面窗-{o['mark']}-{w}","门窗",o["x"],z+900,lambda:window(w,2000))
        s.dim(z,z+3600,left,left-2650,True)
        # The near column is a window-edge chain. Do not attach it to the downpipe.
        o=m["facade"][0]
        jamb=o["x"]-o["width"]/2
        s.dim(z,z+900,left,left-1400,True,other=jamb)
        s.dim(z+900,z+2900,jamb,left-1400,True)
        s.dim(z+2900,z+3600,jamb,left-1400,True,other=left)
        s.level(right,z)
        last=m["facade"][-1]
        for yy in (z+900,z+2900):
            s.line("尺寸",last["x"]+last["width"]/2,yy,right+1650,yy)
            s.level(right+1650,yy)
    def entry_door():
        s.rect("0",-1200,0,1200,2700)
        s.line("0",0,0,0,2700)
        for sign in (-1,1):
            s.line("0",0,0,sign*1200,1350,0,2700)
    s.block("立面门-M1-双扇","门窗",x,0,entry_door)
    for sign in (-1,1):
        xx=x+sign*1950
        s.rect("门窗",xx-750,700,xx+750,2700)
        s.rect("门窗",xx-680,770,xx+680,2630)
    s.rect("轮廓",x-3250,2980,x+3250,3100)
    s.level(x+1050,3100)
    s.level(right-850,e["plinthTop"])
    s.level(right,18000)
    s.level(right,h)
    s.level(right+1450,-450)
    s.dim(-450,h,left,left-3800,True)
    s.dim(18000,h,left,left-2650,True)
    s.dim(-450,0,left,left-2650,True,move=-850)
    for i,a in enumerate(g["x"]):
        s.line("轴线",a,-3950,a,19800)
        s.tag(a,-4350,str(i+1))
    s.chain(g["x"],-450,-2150)
    s.dim(left,right,-450,-3125)
    s.chain([x-2700,x-1200,x+1200,x+2700],0,-1310)
    edges=[p for o in m["facade"] for p in (o["x"]-o["width"]/2,o["x"]+o["width"]/2)]
    s.chain([left,*edges,right],17300,20250)
    s.chain(g["x"],h,21200)
    s.dim(left,right,h,22150)
    s.dim(x-3250,x+3250,3100,3950)
    for a,b,text in [(7100,500,"灰色石材勒脚"),(m["roof"]["pipes"][2]+65,14100,"DN100 雨水管"),
                     (10000,18150,"浅色外墙涂料")]:
        sign=-1 if b==14100 else 1
        y=b+(-540 if b==500 else 270)
        s.line("尺寸",a,b,a+sign*440,y,a+sign*2850,y)
        s.txt(a+sign*1620,y+185,text,2.4)


def roof(s,m):
    outline(s,m,True)
    grid,rf=m["grid"],m["roof"]
    a,b,x,y=grid["outline"]
    t=rf["parapet"]
    for q in ((a,b,x,y),(a+t,b+t,x-t,y-t)):
        s.rect("墙体",*q)
    ridge=(b+y)/2
    s.line("屋面",a+t,ridge,x-t,ridge)
    s.txt(x-3200,ridge+245,"分水线")
    pipes=rf["pipes"]
    for edge,sign in ((b,1),(y,-1)):
        gutter=edge+sign*(t+rf["gutter"])
        center=gutter-sign*rf["gutter"]/2
        s.line("屋面",a+t,gutter,x-t,gutter)
        def outlet():
            s.rect("0",-100,-100,100,100)
            s.line("0",-100,-100,100,100)
            s.line("0",-100,100,100,-100)
            for d in (-50,50):
                s.line("0",d,-100,d,-470)
            s.add("C","0",[0,-535,65])
        for xx in pipes:
            s.block("雨水口-200-管130","屋面",xx,center,outlet,0 if sign>0 else 180)
        for u,v in [(a+t,pipes[0]-130),(x-t,pipes[-1]+130)]:
            s.arrow("屋面",u,center,v,center,.45)
        for u,v in zip(pipes,pipes[1:]):
            mid=(u+v)/2
            s.line("屋面",mid,edge+sign*t,mid,gutter)
            for xx in (u,v):
                s.arrow("屋面",mid,center,xx+(160 if xx<mid else -160),center,.8)
                s.txt((mid+xx)/2,gutter+sign*370,"1%",2.5)
        for xx in (4150,13200,22200,31200,40250):
            s.arrow("屋面",xx,ridge-sign*450,xx,gutter+sign*1200)
            s.txt(xx+530,(ridge+gutter)/2,"2%",2.7)
    # A single 900 opening; all references originate on the opening or the nearby axes.
    hx,hy,ww,hh=rf["hatch"]
    u,v=hx+ww,hy+hh
    s.rect("屋面",hx,hy,u,v)
    s.line("屋面",hx,hy,u,v)
    s.line("屋面",hx,v,u,hy)
    axis=max(z for z in grid["x"] if z<hx)
    s.chain([axis,hx,u,axis+3600],v,v+1600)
    s.dim(axis,axis+3600,v,v+2520)
    s.chain([grid["y"][2],hy,v],hx,hx-1650,True)
    s.dim(grid["y"][2],v,hx,hx-2450,True)
    s.line("尺寸",u,hy,u+880,hy-1150,u+3860,hy-1150)
    s.txt(u+2370,hy-950,"上人孔 900×900",2.5)
    p=pipes[2]
    s.line("尺寸",p,b+450,p-1300,b+2110,p-5450,b+2110)
    s.txt(p-3350,b+2370,"雨水口配DN100管  8组",2.5)
    s.level(a+1150,y,19200)
    s.level(x-6200,ridge,rf["ridge"])


def draw(model, revision, identity=None):
    fields = {} if identity is None else identity
    if type(fields) is not dict or fields.keys()-IDENTITY.keys():
        raise ValueError("图签仅接收指定的本机字段")
    for key,t in fields.items():
        maximum = 24 if key in ("COURSE","PROJECT") else 14
        if type(t) is not str or not t.isprintable() or len(t)>maximum or "|" in t:
            raise ValueError("图签字段超长或含控制字符")
    if fields.get("STUDENT_ID"):
        number=fields["STUDENT_ID"]
        if not re.fullmatch("[0-9]+",number) or int(number[-1])%2 != int(model["components"]["slab"]==130):
            raise ValueError("学号和任务书尾号分组不符")
    result = dict(format="plotnib/course-draft/1", revision=revision, selection=model["id"], sheets=[])
    for i,(fn,origin) in enumerate(zip((ground,section,elevation,detail,roof),
                                      ((22200,6250),(8250,7000),(22200,7050),(1800,2350),(22200,7050)))):
        s=Sheet(model["sheets"][i])
        fn(s,model)
        s.title(*origin,fields)
        result["sheets"].append(s.publish())
    return result
