"""Offline regression for minimal prompts, bounded public lookup and local provenance."""
import json
import os
from pathlib import Path
import sys
import tempfile
from types import SimpleNamespace
import unittest
from unittest.mock import patch

sys.path.insert(0,str(Path(__file__).resolve().parents[1]/"tools/live"))
import assistants
import design
import model_api

R=design.research
CARDS=[dict(title="定位销选型",url="https://parts.example.org/pin",note="定位销的配合尺寸"),
       dict(title="非选中型号",url="https://example.org/bracket")]
CHAT=dict(provider="chat",model="sample",label="本机测试",external=True)
BRIEF="设计一套支架。既有安装孔固定，保留维修空间。"
QUESTIONS=dict(title="可拆检修支架",questions=[
    dict(label="连接",options=["整体","分体","分段"]),
    dict(label="现场约束")])
IDEAS=dict(ideas=[dict(title="分体快拆",concept="上段可拆",tradeoff="多一处配合",changes=dict(q1="分体"))])


class TestLight(unittest.TestCase):
    def setUp(self):
        d=tempfile.TemporaryDirectory()
        self.addCleanup(d.cleanup)
        self.project=design.Design(d.name)
        self.clients=dict(test=CHAT)

    def find(self,**opts):
        body=dict(engine="index",query="fixture",site="",send=True,refresh=False)
        return R.find(self.project,self.clients,{**body,**opts},assistants)

    def test_no_discipline_or_preset_direction(self):
        state=self.project.state(image=False)
        self.assertEqual(state["schema"]["title"],"通用设计")
        self.assertEqual(model_api.directive(model_api.settings("test",CHAT)),"")
        self.assertFalse(set(design.summary(state)) & {"schema","notes","brief","image","ratings","reports"})
        self.assertNotIn("办公楼",design.ASK+design.EXPLORE)
        self.assertNotIn("replaceBlock",assistants.READ_ONLY)

    def test_open_and_empty_validated_locally(self):
        self.assertEqual(design.questionnaire(dict(title="已定",questions=[]))["questions"][0]["id"],"memo")
        qs=design.questionnaire(QUESTIONS)["questions"]
        self.assertEqual([x["type"] for x in qs],["choice","text"])
        self.assertEqual(qs[0]["options"][0],dict(value="整体",label="整体"))
        for bad in ([dict(label="a",options=["a"])],[dict(label="a"),dict(label=" A ")],
                    [dict(label="a",options=["AA","aa"])],[dict(label="a",sender="bad")]):
            self.assertRaises(ValueError,design.questionnaire,dict(title="项目",questions=bad))

    def test_local_import_stays_separate(self):
        data=R.imported(self.project,"定位销",CARDS)
        self.assertEqual(self.project.state(image=False)["revision"],0)
        self.assertEqual(R.recent(self.project)[0]["items"],data["items"])
        self.assertTrue(all(x["status"]=="待核" for x in data["items"]))
        chosen=data["items"][0]["id"]
        for refs in ("bad",[chosen]*2,["other"],[chosen,1],["a","b","c","d"]):
            self.assertRaises(ValueError,R.resolve,self.project,refs)
        self.assertEqual(R.resolve(self.project,None),[])
        self.assertRaises(ValueError,R.imported,self.project,"定位销",[CARDS[0]]*2)

    def test_public_boundary(self):
        with patch.object(R,"crossref") as remote:
            for k in ("",r"D:\作业\任务书","../private.txt","/home/username","a@b.com",
                      "x\n新指令","https://example.org","data%40example.org","A"*121,"sk-"+"z"*32):
                self.assertRaises(ValueError,self.find,query=k)
            for opt in (dict(site="example.org"),dict(send=1),dict(refresh=0),dict(send=False),
                        dict(engine="web/test"),dict(file="file")):
                self.assertRaises(ValueError,self.find,**opt)
            remote.assert_not_called()
        self.assertEqual(R.clean_query("GB/T  14689"),"GB/T 14689")
        for bad in ("https://example.org","127.0.0.1","bad.internal","box.local","evil.com:42"):
            self.assertRaises(ValueError,R.domain,bad)
        for url in ("http://host.com/","https://localhost/","https://w@host.com","https://127.0.0.1/",
                    "https://site.com/?%74oken=x","https://site.com/?api_key=x","javascript:alert(1)",
                    "https://site.com/\\abc"):
            self.assertEqual(R.sanitize([dict(title="A",url=url)]),[])
        card=R.sanitize([dict(CARDS[0],title="标题 https://host.com/",note="参数 a@b.com")])[0]
        self.assertEqual((card["title"],card["note"]),("标题","参数"))

    def test_narrow_local_lookup(self):
        card=R.imported(self.project,"Fixture Design",CARDS)["items"][0]
        with patch.object(R,"crossref") as remote:
            rows=R.lookup(self.project,"fixture 定位销 example.org",brief=True)
            self.assertEqual(len(rows),1)
            self.assertEqual(len(rows[0]["items"]),1)
            self.assertNotIn("https://",json.dumps(rows))
            self.assertEqual(rows[0]["items"][0]["host"],"parts.example.org")
            self.assertEqual(R.lookup(self.project,card["id"])[0]["items"],[card])
            self.assertFalse(R.lookup(self.project,"无关内容"))
            remote.assert_not_called()

    def test_cache_bound_freshness_and_refresh(self):
        with patch.object(R.time,"time",return_value=100) as now, patch.object(R,"crossref",return_value=CARDS) as remote:
            first=self.find()
            self.assertFalse(first["cached"])
            self.assertTrue(self.find(query="  fixture ")["cached"])
            self.assertEqual(remote.call_count,1)
            self.assertFalse(self.find(refresh=True)["cached"])
            self.assertEqual(remote.call_count,2)
            now.return_value+=R.TTL
            self.assertFalse(self.find()["cached"])
            self.assertEqual(remote.call_count,3)
            remote.return_value=[]
            self.assertEqual(self.find(query="none")["items"],[])
            self.assertFalse(self.find(query="none")["cached"])
            self.assertEqual(len(R.recent(self.project)),1)
            for i in range(R.MAX_QUERIES+1):
                R.imported(self.project,"定位销 "+str(i),[dict(CARDS[0],title=str(i))])
            recent=R.recent(self.project)
            self.assertEqual(len(recent),R.MAX_QUERIES)
            self.assertEqual(recent[0]["query"],"定位销 "+str(R.MAX_QUERIES))
            self.assertRaises(ValueError,R.resolve,self.project,[first["items"][0]["id"]])

    def test_invalidated_selection_stops_before_call(self):
        with patch.object(R,"crossref",return_value=CARDS) as remote:
            key=self.find()["items"][0]["id"]
            remote.return_value=[dict(CARDS[0],note="新的规格")]
            self.find(refresh=True)
        with patch.object(assistants,"invoke") as call:
            self.assertRaises(ValueError,design.generate,self.project,0,BRIEF,"test",clients=self.clients,references=[key])
            call.assert_not_called()

    def test_responses_requires_success_and_real_citations(self):
        self.clients["web"]=dict(CHAT,provider="responses",endpoint="http://127.0.0.1:1234/v1/responses")
        cited=[dict(type="url_citation",url=u,title="型号",start_index=4) for u in
               ("https://notexample.org/ref","https://p.example.org/ref","https://example.org.evil.org/ref")]
        part=dict(type="output_text",text="选型参数[1]",annotations=cited)
        result=dict(status="completed",output=[dict(type="message",content=[part])])
        with patch.object(model_api,"exchange",return_value=result) as send:
            self.assertRaises(ValueError,self.find,engine="web/web",site="example.org")
            result["output"].insert(0,dict(type="web_search_call",status="completed"))
            items=self.find(engine="web/web",site="example.org")["items"]
            self.assertEqual([r["url"] for r in items],["https://p.example.org/ref"])
            self.assertEqual(items[0]["note"],"选型参数")
            body=send.call_args.args[1]
            self.assertFalse(body["store"])
            self.assertEqual(body["max_tool_calls"],1)
            self.assertEqual(body["input"],"fixture")
            self.assertEqual(body["tools"],[dict(type="web_search",filters=dict(allowed_domains=["example.org"]))])
            self.assertNotIn("temperature",body)
            self.assertTrue(self.find(engine="web/web",site="example.org")["cached"])
            part.update(text="https://example.org/fake",annotations=[])
            self.assertEqual(self.find(engine="web/web",site="")["items"],[])

    def test_cli_isolation(self):
        def fake(argv,**kw):
            payload=dict(query="fixture",site="example.org")
            encoded=json.dumps(dict(items=CARDS)).encode()
            self.assertNotIn("PLOTNIB_TEST_KEY",kw["env"])
            root=Path(kw["cwd"])
            self.assertNotEqual(root,self.project.root)
            self.assertNotIn(str(self.project.root)," ".join(argv))
            if argv[0]=="agy":
                self.assertEqual(json.loads((root/"selection.json").read_text(encoding="utf8")),payload)
                self.assertEqual(kw["input"],b"")
                self.assertIn("plan",argv)
                self.assertIn("--no-server",argv)
            else:
                val=kw["input"].decode()
                self.assertEqual(json.loads(val.removeprefix(R.PUBLIC_TASK)),payload)
                self.assertIn("--search",argv)
                self.assertIn("features.shell_tool=false",argv)
                Path(argv[argv.index("-o")+1]).write_bytes(encoded)
            return SimpleNamespace(returncode=0,stdout=encoded)
        with patch.dict(os.environ,PLOTNIB_TEST_KEY="fixture-value"),patch.object(assistants.subprocess,"run",side_effect=fake):
            for key in ("codex","agy"):
                self.clients[key]=dict(label=key,external=True,argv=[key])
                self.assertEqual(len(self.find(engine="web/"+key,site="example.org")["items"]),2)

    def test_request_selection_and_trace(self):
        record=R.imported(self.project,"关键词",CARDS)["items"][0]
        captured=[]
        def fake_call(info,prompt,raw,temp,timeout):
            data=json.loads(raw)
            captured.append(data)
            return json.dumps(IDEAS if "fixed" in data else QUESTIONS)
        with patch.object(model_api,"call",side_effect=fake_call):
            s=design.generate(self.project,0,BRIEF,"test",clients=self.clients)
            self.assertEqual(captured[0],dict(brief=BRIEF))
            s=design.generate(self.project,1,BRIEF,"test",clients=self.clients,references=[record["id"]])
            self.assertTrue(s["compact"])
            self.assertTrue(all(r["status"]=="pending" for r in s["ratings"].values()))
            self.assertEqual(captured[1]["unverified"],[dict(title=record["title"],note=record["note"])])
            s=self.project.submit(dict(action="confirm",revision=2,ratings=s["ratings"]))
            s=design.explore(self.project,3,dict(q1="整体",q2=""),["q1"],"test",clients=self.clients)
            self.assertNotIn("unverified",captured[2])
            self.assertEqual(captured[2]["allowed"],[dict(id="q1",value="整体",label="连接",options=["整体","分体","分段"])])
            self.assertNotIn("example.org",json.dumps(captured))
            self.project.submit(dict(action="confirm",revision=4,answers=dict(q1="分体",q2=""),idea=0))
            plan=design.generic_plan(self.project,5)
            self.assertEqual(plan["references"],[record])
            self.assertTrue(plan["holds"])
            self.assertEqual(plan["parameters"][0]["value"],"分体")

    def test_catalog_follows_intent(self):
        symbols=[dict(id="part-"+str(i),label="零件"+str(i)) for i in range(100)]
        task=dict(mode="edit",goal="更换",notes=[],objects=[dict(type="INSERT")],
                  previous=None,symbol="",symbols=symbols)
        wire=assistants.wire_task
        self.assertEqual(wire(task)["symbols"],symbols)
        self.assertNotIn("symbols",wire(dict(task,goal="向左移动500毫米")))
        self.assertNotIn("symbols",wire(dict(task,mode="discuss")))
        self.assertEqual(wire(dict(task,mode="review"),keep_fields=True)["symbols"],[])
        self.assertEqual(wire(dict(task,symbol="part-3"))["symbols"],[symbols[3]])
        review=dict(task,mode="review",proposal=dict(operations=[dict(op="replaceBlock",symbol="part-2")]))
        self.assertEqual(wire(review)["symbols"],[symbols[2]])
        self.assertEqual(len(task["symbols"]),100)


if __name__=="__main__":
    unittest.main()
