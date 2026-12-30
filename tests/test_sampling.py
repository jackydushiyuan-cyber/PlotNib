"""Checks HTTP wire data and both workflows with anonymous local fixtures only."""
import json
from http.server import BaseHTTPRequestHandler, ThreadingHTTPServer
import os
from pathlib import Path
import sys
import tempfile
import threading
import unittest
from unittest.mock import patch
from urllib.request import Request, urlopen
from urllib.error import HTTPError

ROOT=Path(__file__).resolve().parents[1]
sys.path.insert(0,str(ROOT/'tools/live'))
import assistants, design, model_api, live, jobs

def question():
    def choice(k,*opts):
        return dict(id=k,label=k,type="choice",default=opts[0],options=[dict(value=x,label=str(x)) for x in opts])
    return dict(format="plotnib/questions/1",title="工装夹具",sources=[
        dict(id="request",title="用户要求",reference="简述",note="固定孔距",group="项目",priority=80,
             suggests=dict(interface="bolt"))],
        questions=[choice("mount","left","back","right","both"),choice("interface","bolt","snap"),
            choice("pitch",80,100),dict(id="width",type="number",min=100,max=600,step=10,default=230,label="宽度",unit="mm"),
            dict(id="note",label="限制",default="保持外廓",type="text")])


def ideas(*items):
    return dict(ideas=[dict(title="构思"+str(i),concept="模块分区"+str(i),tradeoff="维护空间待核",changes=a)
                       for i,a in enumerate(items)])


class FakeService(BaseHTTPRequestHandler):
    def log_message(self,*args): pass
    def do_POST(self):
        spec=self.server
        body=json.loads(self.rfile.read(int(self.headers['Content-Length'])))
        spec.requests.append((self.path,body,dict(self.headers)))
        self.send_response(spec.code)
        if spec.code==307:
            self.send_header('Location',spec.url+'/bounce')
        self.end_headers()
        content=json.dumps(spec.result,ensure_ascii=False)
        if self.path.endswith('/responses'):
            result=dict(output=[dict(type='reasoning'),dict(type="message",content=[dict(type="output_text",text=content)])])
        elif self.path.endswith('generateContent'):
            result=dict(candidates=[dict(content=dict(parts=[dict(text="hidden",thought=True),dict(text=content)]))])
        elif self.path.endswith('/api/chat'):
            result=dict(done=True,message=dict(content=content))
        else:
            result=dict(choices=[dict(message=dict(content=content))])
        self.wfile.write(json.dumps(result).encode())


class Sampling(unittest.TestCase):
    @classmethod
    def setUpClass(cls):
        cls.srv=ThreadingHTTPServer(('127.0.0.1',0),FakeService)
        cls.srv.url='http://127.0.0.1:'+str(cls.srv.server_port)
        cls.thread=threading.Thread(target=cls.srv.serve_forever,daemon=True)
        cls.thread.start()

    @classmethod
    def tearDownClass(cls):
        cls.srv.shutdown()
        cls.srv.server_close()
        cls.thread.join()

    def setUp(self):
        tmp=tempfile.TemporaryDirectory()
        self.addCleanup(tmp.cleanup)
        self.root=Path(tmp.name)
        self.d=design.Design(self.root)
        self.srv.result=question()
        self.srv.requests=[]
        self.srv.code=200
        self.config={}
        for key,path in (("chat","/v1/chat/completions"),("responses","/v1/responses"),
                         ("ollama","/api/chat"),("gemini","/v1beta/models/demo:generateContent")):
            self.config[key]=dict(label=key,model="demo",provider=key,
                                  endpoint=self.srv.url+path,temperature=[0,1.2])
        self.cli=assistants.profiles(self.config)

    def test_wire(self):
        with patch.dict(os.environ,PLOTNIB_SAMPLE_KEY="dummy-transport-test"):
            for key in self.config:
                profile=dict(self.cli[key],keyEnv="PLOTNIB_SAMPLE_KEY")
                for heat in (None,0,0.93,1.2):
                    reply=assistants.invoke(key,profile,dict(brief="无图纸"),prompt=design.ASK,
                                         sampling=dict(temperature=heat,angle="service"))
                    self.assertEqual(reply,question())
                    path,body,heads=self.srv.requests[-1]
                    self.assertEqual(path,self.config[key]["endpoint"][len(self.srv.url):])
                    self.assertNotIn("top_p",body)
                    self.assertNotIn("dummy-transport-test",str(body))
                    self.assertIn("dummy-transport-test",str(heads))
                    self.assertIn(model_api.ANGLES["service"],str(body))
                    self.assertIn("无图纸",str(body))
                    nesting={"ollama":"options","gemini":"generationConfig"}
                    box=body.get(nesting[key],{}) if key in nesting else body
                    if heat is None:
                        self.assertNotIn("temperature",str(body))
                    else:
                        self.assertEqual(box["temperature"],heat)
                        self.assertEqual(str(body).count("temperature"),1)
                self.assertNotIn("keyEnv",model_api.public(key,profile))
                self.assertNotIn("endpoint",model_api.public(key,profile))
        self.assertEqual(len(self.srv.requests),16)

    def test_default_is_omit_and_explicit_opt_in(self):
        cfg=dict(self.config["chat"])
        cfg.pop("temperature")
        info=assistants.profiles({"chat":cfg})["chat"]
        self.assertNotIn("temperature",info)
        for key,profile in (("chat",info),("agy",{"external":True}),("codex",{"external":True})):
            with self.assertRaises(ValueError):
                assistants.invoke(key,profile,{},prompt=design.ASK,sampling=dict(temperature=0))
        for n in (False,True,-1,1.201,3,"0.5",[],float('nan'),float('inf')):
            with self.assertRaises(ValueError):
                model_api.settings('chat',self.cli['chat'],dict(temperature=n))
        for data in ({"endpoint":"elsewhere"},{"angle":"bogus"},{"top_p":.1},{"temperature":.5,"seed":3}):
            with self.assertRaises(ValueError):
                model_api.settings('chat',self.cli['chat'],data)
        self.assertFalse(self.srv.requests)
        for model in ("gemini-3.6-flash","gemini-4-pro"):
            info=model_api.profile(dict(self.config["chat"],model=model))
            self.assertNotIn("temperature",info)
            self.assertIn("limitation",info)
        for name in model_api.ANGLES:
            chosen=model_api.settings('codex',{},dict(angle='auto'),previous=name)
            self.assertNotEqual(name,chosen["angle"])
            self.assertIsNone(chosen["field"])

    def test_invalid_profiles(self):
        cfg=self.config["chat"]
        for override in (dict(endpoint="http://example.invalid/api"),dict(endpoint="https://user:pass@example.invalid/api"),
                         dict(endpoint="https://example.invalid/api?key=example"),dict(temperature=[0,3]),
                         dict(temperature=[0,False]),dict(temperature=[1,1]),dict(temperature=True),
                         dict(keyEnv="HOME"),dict(provider="other"),dict(apiKey="example")):
            with self.assertRaises(ValueError):
                assistants.profiles(dict(a=dict(cfg,**override)))
        with patch.dict(os.environ, {"PLOTNIB_SAMPLE_KEY":""}):
            with self.assertRaises(ValueError):
                assistants.invoke("chat",dict(self.cli["chat"],keyEnv="PLOTNIB_SAMPLE_KEY"),{},prompt=design.ASK)
        self.assertFalse(self.srv.requests)

    def test_session_configuration(self):
        with live.Service(None,self.d) as srv:
            for p in model_api.PRESETS:
                cfg=dict(preset=p,model="test",adjustable=True)
                info=srv.connect_model(cfg)
                self.assertEqual(info["client"]["temperature"],[0,2])
                self.assertEqual(srv.connect_model(cfg),info)
                self.assertEqual(assistants.profiles(info["config"])[info["client"]["id"]],srv.clients[info["client"]["id"]])
                for extra in [dict(endpoint=self.srv.url),dict(keyEnv="SOME_ENV"),dict(argv=[]),
                              dict(preset="other"),dict(adjustable=1),dict(model="../../other"),dict(model="sk-example")]:
                    with self.assertRaises(ValueError):
                        srv.connect_model(dict(cfg,**extra))
            info=srv.connect_model(dict(preset="gemini",model="gemini-3.6-flash",adjustable=True))
            self.assertNotIn("temperature",info["client"])
            self.assertNotIn("temperature",next(iter(info["config"].values())))
            self.assertFalse(self.srv.requests)
            self.assertEqual(self.d.state()["revision"],0)

    def test_no_automatic_fallback_or_redirect(self):
        for status in (400,307,422,429,503):
            self.srv.code=status
            with self.assertRaisesRegex(ValueError,str(status)):
                design.generate(self.d,0,"匿名","chat",self.config,dict(temperature=.8))
            self.assertEqual(self.d.state()["revision"],0)
        self.assertEqual(len(self.srv.requests),5)
        self.assertTrue(all(path.endswith('completions') for path,*_ in self.srv.requests))

    def test_process_adapter_and_cli(self):
        import subprocess
        fn=self.root/'echo.py'
        fn.write_text('import json,sys\nprint(json.dumps(json.load(sys.stdin)))',encoding="utf8")
        profile=assistants.profiles({"bridge":dict(label="stdin",argv=[sys.executable,"-I","-X","utf8",str(fn)],temperature=[0,1])})
        result=assistants.invoke('bridge',profile['bridge'],{"brief":"test"},prompt=design.ASK,sampling=dict(temperature=0,angle="modular"))
        self.assertEqual(result['sampling'],{"temperature":0})
        self.assertIn(model_api.ANGLES['modular'],result['instructions'])
        seen=[]
        def fake(argv,**kw):
            seen.append((argv,kw))
            if "-o" in argv:
                Path(argv[argv.index("-o")+1]).write_text("{}",encoding="utf8")
            return subprocess.CompletedProcess(argv,0,stdout=b"{}")
        with patch.dict(os.environ,PLOTNIB_SAMPLE_KEY="private"),patch("assistants.subprocess.run",fake):
            for key in ('agy','codex'):
                assistants.invoke(key,dict(argv=[key]),{"brief":"test"},prompt=design.ASK,sampling=dict(angle="workflow"))
        for argv,kwargs in seen:
            self.assertNotIn("temperature",str(argv))
            self.assertNotIn("--effort",argv)
            self.assertIn(model_api.ANGLES['workflow'],str(argv)+kwargs['input'].decode())
            self.assertNotIn('PLOTNIB_SAMPLE_KEY',kwargs['env'])

    def starting(self):
        self.assertNotIn("办公楼",str(self.d.state()))
        s=design.generate(self.d,0,"保持孔位","chat",self.config,dict(temperature=.5))
        self.assertEqual(s["groups"],["项目","规范"])
        self.assertEqual(s["generation"]["temperature"],.5)
        self.assertEqual(s["ratings"]["request"]["status"],"pending")
        s["ratings"]["request"]["status"]="verified"
        s=self.d.submit(dict(revision=1,action="confirm",ratings=s["ratings"]))
        self.assertEqual(s["flexible"],["mount"])
        return {q["id"]:q["default"] for q in s["schema"]["questions"]}

    def test_only_standards_and_cli_defaults(self):
        schema=question()
        schema["sources"][0]["group"]="规范"
        self.assertEqual(design.groups(design.initial(schema)),("项目","规范"))
        self.assertEqual(design.groups(design.initial(design.sample())),("课设","规范"))
        for flags,expected in (([],design.generic()),(["--office-demo"],design.sample())):
            with patch.object(sys,"argv",["design.py","--root",str(self.root),*flags,"sample"]):
                self.assertEqual(design.main(),expected)

    def test_handoff(self):
        answers=self.starting()
        self.srv.result=ideas(dict(mount="right"),dict(mount="back"))
        s=design.explore(self.d,2,answers,["mount"],"ollama",self.config,dict(temperature=.75,angle="workflow"))
        self.assertEqual(s["stage"],1)
        self.assertNotIn("answers",s)
        self.assertNotIn("selectedIdea",s)
        self.assertEqual(s["ideas"]["base"],answers)
        self.assertEqual(s["ideas"]["sampling"]["field"],"options.temperature")
        task=json.loads(self.srv.requests[-1][1]["messages"][1]["content"])
        self.assertEqual(task["brief"],"保持孔位")
        self.assertFalse({"sources","ratings","notes","history","image","path","token"}&task.keys())
        self.assertEqual([q['id'] for q in task["allowed"]],["mount"])
        with self.assertRaises(ValueError):
            self.d.submit(dict(action="confirm",revision=3,answers=answers,idea=0))
        s=self.d.submit(dict(action="confirm",revision=3,answers=dict(answers,mount="back"),idea=1))
        self.assertEqual(s["selectedIdea"]["title"],"构思1")
        self.assertEqual(design.generic_plan(self.d,4)["parameters"][0]["display"],"back")
        self.assertEqual(design.generic_plan(self.d,4)["idea"]["sampling"]["temperature"],.75)
        self.assertEqual(design.generic_plan(self.d,4)["generation"]["temperature"],.5)
        self.assertEqual(design.generic_plan(self.d,4)["groups"],["项目","规范"])
        s=self.d.submit(dict(action="back",revision=4,target=1))
        self.assertNotIn("selectedIdea",s)
        self.assertNotIn("ideas",s)
        self.assertEqual(s["previousAnswers"]["mount"],"back")
        with self.assertRaises(ValueError):
            design.generic_plan(self.d,4)
        self.assertEqual(self.d.state(4)["selectedIdea"]["title"],"构思1")

    def test_pinned_and_invalid(self):
        ans=self.starting()
        for vary in (["interface"],["pitch"],["width"],["note"],["unknown"],["mount","mount"],["mount",1]):
            with self.assertRaises(ValueError):
                design.explore(self.d,2,ans,vary,"chat",self.config)
        with self.assertRaises(ValueError):
            design.explore(self.d,1,ans,["mount"],"chat",self.config)
        self.assertEqual(len(self.srv.requests),1)
        for item in (ideas(dict(mount="right",width=200)),ideas(dict(pitch=100)),ideas(dict(note="new")),
                     ideas(dict(mount="left")),ideas(dict(mount="none")),ideas(dict(mount=True)),
                     ideas(dict(mount="back"),dict(mount="back")),ideas({}),ideas(),{"operations":[]}):
            self.srv.result=item
            with self.assertRaises(ValueError):
                design.explore(self.d,2,ans,["mount"],"chat",self.config)
            self.assertEqual(self.d.state()["revision"],2)
        self.srv.result=ideas({},{},{})
        s=design.explore(self.d,2,ans,[],"chat",self.config)
        self.assertEqual(len(s["ideas"]["items"]),3)
        with self.assertRaises(ValueError):
            design.explore(self.d,3,ans,[],"chat",self.config)
        self.assertEqual(self.d.state()["revision"],3)

    def test_generic_discipline_manual(self):
        s=self.d.state()
        self.d.submit(dict(action="confirm",title="暖通布置",ratings=s["ratings"],revision=0))
        ans=dict(goal="比较送风与回风组织",fixed="已有风口保持原位")
        self.srv.result=ideas({},{})
        s=design.explore(self.d,1,ans,[],"responses",self.config,dict(angle="auto"))
        self.d.submit(dict(action="confirm",revision=2,answers=ans,idea=0))
        plan=design.generic_plan(self.d,3)
        self.assertEqual(plan["project"],"暖通布置")
        self.assertEqual(plan["idea"]["changes"],{})
        self.assertNotIn("办公楼",str(plan))
        self.assertFalse((self.root/"drawing.dwg").exists())

    def test_general_sheet_protection_and_review(self):
        from base64 import b64decode
        d=self.d
        def step(action="confirm",**fields):
            return d.submit(dict(revision=d.state()["revision"],action=action,**fields))
        def register(kind,payload):
            return d.provide(d.state()["revision"],kind,payload)
        step(ratings=d.state()["ratings"],title="机架与支撑")
        step(answers=dict(goal="比较位置",fixed="接口保持不变"))
        register("image",b64decode("iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAQAAAC1HAwCAAAAC0lEQVR42mNk+A8AAQUBAScY42YAAAAASUVORK5CYII="))
        step()
        with self.assertRaises(ValueError):
            d.office(d.state()["revision"])
        drawings=[self.root/(key+".dwg") for key in ("base","frame","detail")]
        for path in drawings:
            path.write_bytes(b"AC1032-test-header")
        register("cad",drawings)
        step()
        step("feedback",sheets=["frame.dwg"],note="只换承托形式")
        drawings[0].write_bytes(b"AC1032-changed")
        with self.assertRaises(ValueError):
            register("cad",drawings)
        drawings[0].write_bytes(b"AC1032-test-header")
        drawings[1].write_bytes(b"AC1032-adjusted")
        self.assertEqual(register("cad",drawings)["replaced"],["frame.dwg"])
        step()
        report=[dict(group=g,title="仅测试",status="待核",evidence="无实物") for g in ("项目","规范")]
        self.assertEqual(register("audit",report)["groups"],["项目","规范"])
        step()
        step(decision="open",note="仅演练")
        register("delivery",drawings)
        self.assertEqual(step(acknowledge=True)["stage"],7)

    def test_discussion_and_no_sampling_in_review(self):
        raw=(ROOT/'web/lesson/view.json').read_bytes()
        notes=(ROOT/'web/lesson/comments.json').read_text(encoding='utf8')
        q=jobs.Queue(self.root,raw,self.root,clients=self.config)
        self.addCleanup(q.close)
        self.srv.result=dict(operations=[],message="仅讨论")
        args=dict(action="submit",comments=notes,client="chat",sampling={"temperature":.3})
        for mode in ("review","edit"):
            with self.assertRaises(ValueError):
                q.action(dict(args,mode=mode))
        j=q.action(dict(args,mode="discuss",reviewer="responses"))
        q.pool.submit(lambda: None).result(10)
        self.assertEqual(q.get(j['id'])['status'],"done")
        self.assertEqual(self.srv.requests[0][1]['temperature'],.3)
        self.assertNotIn('temperature',self.srv.requests[1][1])
        self.assertNotIn("endpoint",str(q.state()))

    def test_project_web(self):
        with live.Service(None,self.d,custom=self.config) as service:
            t=threading.Thread(target=service.serve_forever,daemon=True)
            t.start()
            def call(name,data=None):
                url=service.origin+service.prefix+name
                headers={"Origin":service.origin,"Content-Type":"application/json","X-PlotNib":"1"}
                with urlopen(Request(url,headers=headers,data=json.dumps(data).encode() if data else None),timeout=5) as res:
                    return json.loads(res.read())
            try:
                clients=call("design-clients")
                self.assertNotIn("endpoint",str(clients))
                bad=dict(client="chat",brief="hello",revision=0,sampling=dict(endpoint=self.srv.url))
                with self.assertRaises(HTTPError) as ex:
                    call("design-generate",bad)
                ex.exception.close()
                self.assertFalse(self.srv.requests)
                s=call("design-generate",dict(bad,sampling={"temperature":.89}))
                s=call("design-action",dict(action="confirm",ratings=s["ratings"],revision=1))
                self.srv.result=ideas({})
                ans={q["id"]:q["default"] for q in s["schema"]["questions"]}
                s=call("design-explore",dict(revision=2,answers=ans,client="ollama",vary=[],sampling=dict(temperature=0)))
                self.assertEqual(s["ideas"]["sampling"]["temperature"],0)
            finally:
                service.shutdown()
                t.join()


if __name__=="__main__": unittest.main()
