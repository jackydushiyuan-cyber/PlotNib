"""Portable regression suite for the five-sheet course profile. No private fixtures or host required."""
import hashlib
import io
import itertools
import json
import sys
import tempfile
import unittest
from base64 import b64decode
from copy import deepcopy
from pathlib import Path
from unittest.mock import patch
from zipfile import ZipFile

sys.path.insert(0, str(Path(__file__).resolve().parents[1] / "tools/live"))
import course as c
import course_draw as draw
import course_check as review
import course_package as pack
import design

PNG=b64decode("iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAQAAAC1HAwCAAAAC0lEQVR42mNk+A8AAQUBAScY42YAAAAASUVORK5CYII=")


def answers(**change):
    return dict(dict(parity="even",detail="full",seats="667",memo=""),**change)


def config(**change):
    return dict(dict(base=dict(c.BASE),scope=list(c.KEYS),locks=[],strength="wide",seed="floor"),**change)


def make(a=None, choice=0):
    a=a or answers()
    return c.contract(a,c.decision(a,config(),choice))


def cad_files():
    return {n:b"AC1027"+str(i).encode()*120 for i,n in enumerate(pack.names(c))}


def records(files):
    return [dict(name=k,size=len(data),sha256=hashlib.sha256(data).hexdigest()) for k,data in files.items()]


class Variants(unittest.TestCase):
    def test_seed_and_spread(self):
        for strength,low,high in [("small",1,1),("balanced",2,3),("wide",4,6)]:
            cfg=config(strength=strength)
            values=c.candidates(cfg)
            self.assertEqual(values,c.candidates(deepcopy(cfg)))
            self.assertEqual(len(set(map(c.sha,values))),3)
            self.assertTrue(all(low<=sum(v[k]!=c.BASE[k] for k in c.KEYS)<=high for v in values))
        picks={c.sha(c.candidates(config(seed=str(k)))) for k in range(20)}
        self.assertGreater(len(picks),15)
        self.assertEqual(c.decision(answers(),config(),0)["id"],c.decision(answers(),config(seed="other"),0)["id"])

    def test_scope_and_lock(self):
        cfg=config(scope=["grid","hatch"],locks=["grid"])
        self.assertEqual(c.candidates(cfg),[dict(c.BASE,hatch="east")])
        self.assertEqual(c.candidates(config(locks=list(c.KEYS))),[])
        self.assertRaises(ValueError,c.decision,answers(),cfg,2)
        previous=c.decision(answers(),cfg,1)
        self.assertRaises(ValueError,c.settings,dict(cfg,base=dict(c.BASE,grid="even")),previous)
        self.assertRaises(ValueError,c.settings,config(seed="  "))
        self.assertRaises(ValueError,c.settings,config(locks=["grid","grid"]))
        self.assertRaises(ValueError,c.settings,config(scope=["unknown"]))
        self.assertRaises(ValueError,c.components,"unset")

    def test_next_page_without_replacement(self):
        for strength in ("small","balanced","wide"):
            cfg=config(scope=["grid","program","ramp","windows"],locks=["hatch"],strength=strength)
            first,total=c.batch(cfg)
            seen=[]
            for i in range((total+2)//3):
                page=dict(cfg,batch=i)
                rows,n=c.batch(page)
                self.assertEqual(total,n)
                self.assertEqual(c.decision(answers(),page,1)["values"],rows[0])
                seen.extend(map(c.sha,rows))
            self.assertEqual(len(seen),total)
            self.assertEqual(len(set(seen)),total)
            self.assertEqual(first,c.candidates(cfg))
            self.assertRaises(ValueError,c.batch,dict(cfg,batch=(total+2)//3))
        for invalid in [-1,"2",True,576]:
            self.assertRaises(ValueError,c.batch,config(batch=invalid))

    def test_all_variants_both_sections_and_seating(self):
        tested=0
        for choices in itertools.product(*(f[1] for f in c.FIELDS.values())):
            for parity,seats in itertools.product(c.SECTIONS,("444","666","667")):
                m=c.contract(answers(parity=parity,seats=seats),dict(id="test",values=dict(zip(c.KEYS,choices))))
                g,st,cw=m["grid"],m["stair"],m["components"]["column"][0]
                self.assertEqual(g["x"][-1],44400)
                self.assertEqual(len(m["structure"]["spec"]["columns"]),32)
                self.assertEqual(len(m["roof"]["pipes"])*2,8)
                self.assertTrue(3900<g["grossM2"]<4100)
                self.assertFalse(st["underDoor"])
                for i in st["bays"]:
                    self.assertEqual(g["wallX"][i]+125,g["x"][i]+cw/2)
                    self.assertEqual(g["wallX"][i+1]-125,g["x"][i+1]-cw/2)
                    self.assertEqual(g["wallX"][i+1]-g["wallX"][i]-250,2*st["flight"]+st["well"])
                tested+=1
        self.assertEqual(tested,3456)

    def test_regression_geometry(self):
        m=make()
        self.assertEqual(m["grid"]["outline"],[-275,-325,44675,17725])
        self.assertEqual([w["x"] for w in m["labels"] if w["mark"]=="C7"],[20250,24150,28150,31700])
        self.assertEqual(m["stair"]["flight"],1450)
        self.assertEqual(make(answers(parity="odd"))["stair"]["flight"],1475)
        self.assertEqual(m["roof"]["hatch"],[7900,10500,900,900])
        with patch.dict(m["facade"][0],width=2100):
            self.assertRaisesRegex(ValueError,"立面",c.check_geometry,m)
        with patch.dict(m["roof"],pipes=[400,400,30000,44000]):
            self.assertRaisesRegex(ValueError,"雨水管",c.check_geometry,m)
        self.assertLess(len(make(answers(detail="typical"))["furniture"]),len(m["furniture"]))
        for key,item,mutate in [("stair","well",160),("entry","rise",300),("roof","hatch",[800,10500,900,900]),
                                ("roof","pipes",[1800]),("stair","going",305)]:
            other=deepcopy(m)
            other[key][item]=mutate
            self.assertRaises(ValueError,c.check_geometry,other)
        for item,key,value in [(m["furniture"][0],"x",-20000),
                               (m["architecture"]["spec"]["openings"][0],"offset",-10),
                               (m["labels"][0],"x",7200)]:
            with patch.dict(item,{key:value}):
                self.assertRaises(ValueError,c.check_geometry,m)
        desk=next(o for o in m["furniture"] if o["role"]=="办公桌" and o["room"]=="综合办公室")
        with patch.dict(desk,x=6100,y=m["grid"]["corridor"][0]-920,angle=0):
            self.assertRaisesRegex(ValueError,"门扇",c.check_geometry,m)

    def test_editable_set_and_private_title(self):
        m=make(answers(memo="手改项不可写进图"))
        result=draw.draw(m,5,dict(STUDENT_ID="000002",COLLEGE="测试学院"))
        self.assertEqual(result["selection"],m["id"])
        self.assertEqual([s["scale"] for s in result["sheets"]],list(c.SCALES))
        for sheet in result["sheets"]:
            attrs=[o["text"] for b in sheet["blocks"] for o in b["parts"] if o["k"]=="V"]
            self.assertEqual(len(attrs),15)
            self.assertIn("COLLEGE|测试学院",attrs)
            self.assertIn("STUDENT_ID|000002",attrs)
            self.assertIn("SHEET_NO|建施-"+sheet["no"],attrs)
            self.assertGreater(sum(o["k"]=="D" for o in sheet["entities"]),10)
        self.assertNotIn("手改项不可写进图",json.dumps(result,ensure_ascii=False))
        self.assertNotIn("测试学院",json.dumps(m,ensure_ascii=False))
        self.assertNotIn("000002",json.dumps(draw.draw(m,5)))
        for invalid in [dict(STUDENT_ID="11"),dict(TEACHER="A|B"),dict(other="x"),dict(MAJOR="超"*20)]:
            self.assertRaises(ValueError,draw.draw,m,5,invalid)

    def test_grade_marker_changes_sides_with_ramp(self):
        for direction in ("west","east"):
            cfg=config(base=dict(c.BASE,ramp=direction))
            m=c.contract(answers(),c.decision(answers(),cfg,0))
            sheet=draw.draw(m,1)["sheets"][0]
            outdoors=[e["p"] for e in sheet["entities"] if e["text"]=="-0.450"]
            self.assertEqual(len(outdoors),1)
            x=outdoors[0][0]-m["entry"]["center"]
            self.assertGreater(x*(1 if direction=="west" else -1),7500)

    def test_wall_thickness_text_follows_the_furniture(self):
        for mode in ("islands","rows","sides"):
            cfg=config(base=dict(c.BASE,desks=mode))
            m=c.contract(answers(),c.decision(answers(),cfg,0))
            notes=m["grid"]["wallNotes"]
            self.assertEqual(set(notes),{"south","north","west","east"})
            self.assertEqual(notes["south"]==3600,mode=="sides")
            self.assertNotEqual(notes["west"],4950)
            thin=draw.draw(m,1)["sheets"][0]["entities"]
            self.assertTrue(any(o["k"]=="D" and o["p"][:4]==[notes["south"],-325,notes["south"],-75]
                                for o in thin))


class Evidence(unittest.TestCase):
    def test_units_and_actual_dimension_anchors(self):
        e={13:["-3525"],23:["3100"],14:["-325"],24:["3100"],1:["3060"],42:["3060"]}
        self.assertTrue(review.has({"dims":[review.dim(e)]},0,-3525,-325,3100))
        e[14]=["-465"]
        e[1]=["3200"]
        self.assertFalse(review.has({"dims":[review.dim(e)]},0,-3525,-325,3100))
        f=dict(dims=[(0,43550,44425,17725,17725,""),(0,44425,44675,17725,17725,"")])
        self.assertTrue(review.span_ok(f,0,43550,44675,17725))
        f["dims"].pop()
        self.assertFalse(review.span_ok(f,0,43550,44675,17725))

    def test_two_copies_on_same_side_not_a_chain(self):
        g=dict(outline=[-275,-325,7475,7225],x=[0,7200],y=[0,6900])
        pairs=[(0,0,7200),(0,-275,7475),(1,0,6900),(1,-325,7225)]
        rows=[(*p,side) for p in pairs for side in [-2000,9500]]
        self.assertTrue(review.perimeter_ok(dict(dimLocations=rows),g))
        rows[1]=rows[0]
        rows.append((0,0,7200,4000))
        self.assertFalse(review.perimeter_ok(dict(dimLocations=rows),g))

    def test_audit_and_title(self):
        self.assertIsNone(review.audit_result("AUDIT"))
        self.assertTrue(review.audit_result("共发现 0 个错误，已修复 0"))
        self.assertFalse(review.audit_result("1 error found, 1 fixed\n0 errors found, 0 fixed"))
        m=make()
        sh=draw.draw(m,5,dict(COLLEGE="学院",MAJOR="专业",TEACHER="指导",TERM="秋",YEAR="学年",
                              STUDENT="学生",STUDENT_ID="02"))["sheets"][0]
        title=dict(x["text"].split("|") for b in sh["blocks"] for x in b["parts"] if x["k"]=="V")
        check=lambda:review.titles_ok(dict(title=title,duplicates=[]),1,c,m,pack)[0]
        self.assertTrue(check())
        title["STUDENT_ID"]="03"
        self.assertFalse(check())
        title["STUDENT_ID"]=""
        self.assertIsNone(check())

    def test_audit_cannot_be_overridden(self):
        row=dict(group="课设",title="洞口",status="未通过",evidence="缺尺寸")
        s=dict(picked=dict(id="base"),reports=dict(cad=[]),
               courseChecks=dict(selection="base",files=[],rows=[row]))
        r=review.merge_audit(s,[],c)
        self.assertEqual(r[0],row)
        self.assertEqual(sum(i["status"]=="待核" for i in r),len(c.SAFETY)+len(review.MANUAL))
        self.assertRaises(ValueError,review.merge_audit,s,[dict(row,status="通过")],c)
        s["picked"]["id"]="changed"
        self.assertRaises(ValueError,review.merge_audit,s,[],c)

    def test_archive_checks(self):
        files=cad_files()
        cad=records(files)
        files["五图.pdf"]=b"%PDF-1.7"
        def archive(names):
            stream=io.BytesIO()
            with ZipFile(stream,"w") as z:
                for name in names:
                    z.writestr(name,b"item")
            return stream.getvalue()
        self.assertEqual(len(pack.unpack(archive(["job/"+n for n in files]))),6)
        for bad in [list(files)+["temp.dwl"],["../x",*list(files)[1:]],["job/x",*list(files)[1:]]]:
            self.assertRaises(ValueError,pack.unpack,archive(bad))
        self.assertRaises(ValueError,pack.unpack,b"broken")
        with patch.object(pack,"check_pdf",return_value=[]):
            self.assertEqual(pack.verify(c,cad,files)["count"],6)
            for key in pack.names(c):
                other=dict(files)
                other[key]=other[key][:-1]+b"x"
                self.assertRaises(ValueError,pack.verify,c,cad,other)
            self.assertRaises(ValueError,pack.verify,c,cad,dict(files,other=b"extra"))
        self.assertRaises(ValueError,pack.check_names,c,[cad[0]]*5)


class Workflow(unittest.TestCase):
    def setUp(self):
        tmp=tempfile.TemporaryDirectory()
        self.addCleanup(tmp.cleanup)
        self.folder=Path(tmp.name)
        self.d=design.Design(self.folder)
        self.s=self.d.setup_course(0)

    def send(self,action="confirm",**kw):
        self.s=self.d.submit(dict(action=action,revision=self.s["revision"],**kw))

    def start(self):
        self.send(ratings=self.s["ratings"])
        self.send(answers=answers(),settings=config(),pick=0)
        self.s=self.d.provide(self.s["revision"],"image",PNG)
        self.send(note="测试草图")

    def test_scope_respects_manual_work(self):
        self.start()
        files=[]
        for name,data in cad_files().items():
            path=self.folder/name
            path.write_bytes(data)
            files.append(path)
        self.s=self.d.provide(self.s["revision"],"cad",files)
        self.send("feedback",note="首层改家具，其他保持",sheets=[files[0].name])
        self.assertEqual(len(self.s["reservedSheets"]),4)
        self.assertIn("首层改家具",self.d.plan(self.s["revision"])["revisions"][-1]["note"])
        rev=self.s["revision"]
        old=files[1].read_bytes()
        files[1].write_bytes(old+b"edit")
        self.assertRaisesRegex(ValueError,"保护",self.d.provide,rev,"cad",files)
        self.assertEqual(self.d.state(image=False)["revision"],rev)
        files[1].write_bytes(old)
        files[0].write_bytes(files[0].read_bytes()+b"revision")
        self.s=self.d.provide(rev,"cad",files)
        self.assertEqual(self.s["replaced"],[files[0].name])
        self.send("back",target=1)
        self.assertNotIn("reservedSheets",self.s)
        self.assertNotIn("cad",self.s["reports"])
        self.assertEqual(self.s["previous"]["index"],0)

    def test_preconditions_and_variants(self):
        self.assertRaises(ValueError,self.d.plan,self.s["revision"])
        self.send(ratings=self.s["ratings"])
        rev=self.s["revision"]
        self.assertRaises(ValueError,self.d.variants,rev-1,answers(),config())
        self.assertRaises(ValueError,self.d.variants,rev,answers(parity="unset"),config())
        preview=self.d.variants(rev,answers(),config())
        self.assertEqual(len(preview["cards"]),4)
        self.assertEqual(self.d.state(image=False)["revision"],rev)
        self.send(answers=answers(),settings=config(),pick=1)
        self.assertRaises(ValueError,self.d.plan,self.s["revision"])

    def test_cli_export_utf8_and_non_overwrite(self):
        self.start()
        path=self.folder/"草图.json"
        argv=["design","--root",str(self.folder),"course-plan","--rev",str(self.s["revision"]),
              "--kind","draft","--out",str(path)]
        with patch.object(sys,"argv",argv):
            result=design.main()
            self.assertEqual(json.loads(path.read_text(encoding="utf8"))["selection"],self.s["picked"]["id"])
            self.assertEqual(result["bytes"],path.stat().st_size)
            self.assertRaises(FileExistsError,design.main)


if __name__=="__main__":
    unittest.main()
