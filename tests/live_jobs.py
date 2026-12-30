"""No CAD, credentials or external services needed."""
import json
import sys
import tempfile
import threading
import unittest
from pathlib import Path
from urllib.request import Request,urlopen
from urllib.error import HTTPError
from unittest.mock import patch
ROOT=Path(__file__).resolve().parents[1]
sys.path.insert(0,str(ROOT/'tools/live'))
import live
from jobs import Queue,parse_reply

lesson=ROOT/'web/lesson'
raw=(lesson/'view.json').read_bytes()
notes=(lesson/'comments.json').read_text(encoding='utf8')


class Work(unittest.TestCase):
    def setUp(self):
        self.folder=tempfile.TemporaryDirectory()
        self.addCleanup(self.folder.cleanup)
        self.path=Path(self.folder.name)
        self.q=Queue(self.path,raw,self.path)
        self.addCleanup(self.q.close)

    def wait(self,j):
        self.q.pool.submit(lambda:None).result(8)
        return self.q.get(j['id'])

    def test_handoff(self):
        q=self.q
        q.clients['mock']=dict(label="Other",external=True)
        seen=[]
        def fake(k,p,t):
            seen.append((k,t))
            return dict(message='核对完成',operations=[])
        with patch('assistants.invoke',fake):
            one=self.wait(q.action(dict(action='submit',client='local',mode='discuss',comments=notes)))
            self.assertEqual(len(seen),1)
            two=self.wait(q.action(dict(action='resume',id=one['id'],goal='继续检查',client='mock',reviewer='local')))
        self.assertEqual(two['review'],'核对完成')
        self.assertEqual([a for a,b in seen],['local','mock','local'])
        self.assertEqual(seen[1][1]['previous']['message'],'核对完成')
        self.assertEqual(seen[0][1]['objects'],seen[1][1]['objects'])
        self.assertIn('proposal',seen[2][1])
        self.assertNotIn('_comments',q.state()['jobs'][0])
        with self.assertRaises(ValueError):
            q.action(dict(action='accept',id=one['id'],indices=[0]))

    def test_stale(self):
        bad=notes.replace("p0001","p0002")
        with self.assertRaises(ValueError):
            self.q.action(dict(action='submit',client='local',mode='edit',comments=bad))
        with self.assertRaises(ValueError):
            self.q.action(dict(action='submit',client='local',reviewer='local',mode='edit',comments=notes))
        (self.path/'plan.dwg').write_bytes(b'AC1027changed')
        with patch('cad_edit.apply') as runner:
            job=self.wait(self.q.action(dict(action='submit',client='local',mode='edit',goal='向右移动100毫米',comments=notes)))
        self.assertEqual(job['status'],'failed')
        self.assertIn('主稿已发生变化',job['message'])
        runner.assert_not_called()

    def test_confinement(self):
        row=dict(sheet="plan.dwg",handle="D7",unit="Millimeters",type="TEXT")
        task=dict(objects=[row],mode="edit",symbol="")
        op=dict(sheet=row['sheet'],handle=row['handle'],op='setText',text='新')
        def parse(*ops):return parse_reply(dict(message='ok',operations=list(ops)),task,{})
        self.assertEqual(parse(op)['operations'],[op])
        for extra in [dict(sheet='other.dwg'),dict(handle='F'),dict(script='run'),dict(text='%<field>%')]:
            with self.assertRaises(ValueError):parse(dict(op,**extra))
        with self.assertRaises(ValueError):parse(op,op)
        task['mode']='review'
        with self.assertRaises(ValueError):parse(op)

    def test_web(self):
        with live.Service(self.q,live.design.Design(self.path),notes.encode()) as s:
            t=threading.Thread(target=s.serve_forever,daemon=True)
            t.start()
            try:
                def call(path,body=None,origin=s.origin):
                    headers={'Origin':origin,'X-PlotNib':'1','Content-Type':'application/json'}
                    with urlopen(Request(s.url+path,body,headers),timeout=8) as r:return r.read()
                self.assertIn(b'dwgLiveComments',call(''))
                self.assertEqual(json.loads(call('live-state'))['jobs'],[])
                with self.assertRaises(HTTPError) as e: call('live-action',b'{}','https://invalid.invalid')
                self.assertEqual(e.exception.code,403)
                e.exception.close()
                for path in ('files/123456789012/1','anything'):
                    with self.assertRaises(HTTPError) as err:call(path)
                    err.exception.close()
                got=json.loads(call('live-action',json.dumps(dict(action='submit',client='local',
                                  mode='review',comments=notes)).encode()))
                self.assertEqual(self.wait(got)['status'],'done')
                self.assertEqual(json.loads(call('design-state'))['stage'],0)
                self.assertIn(b'design-action',call('design'))
            finally:
                s.shutdown()
                t.join()

if __name__=='__main__': unittest.main()
