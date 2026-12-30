"""Offline contract for assistant proposals and the original operator snapshots."""
from copy import deepcopy
from hashlib import sha256
import json
from pathlib import Path
import runpy
import subprocess
import sys
import tempfile
import unittest

ROOT = Path(__file__).resolve().parents[2]
TOOLS = ROOT / 'tools/assistant'
GEN = runpy.run_path(str(TOOLS / 'prepare.py'))
API = runpy.run_path(str(TOOLS / 'edits.py'))
F = runpy.run_path(str(ROOT / 'tests/comments/test_comments.py'))
core = API["core"]
dump = core.compact


def fixtures():
    snapshot, notes = F["make"]()
    # Same handle in two drawings. The drawing, not the handle alone, is the identity.
    d = snapshot['drawings'][0]['drawing']
    label = d['rows'][1]
    label.update(text='会议室', parts=[[4, 0, 0, 220, 0, '会议室', 1, 2, 1]])
    extra = deepcopy(notes['comments'][0]['targets'][0])
    extra['handles'] = ['B']
    notes['comments'].append(dict(number=2, text='修改房间名', targets=[extra]))
    changes = [dict(number=1, sheet='plan.dwg', handle='A', op='move', by=[-120, 0]),
               dict(number=1, sheet='南立面.DWG', handle='A', op='copy', by=[0, 100]),
               dict(number=2, sheet='plan.dwg', handle='B', op='setText', text='小会议室')]
    return snapshot, notes, changes


def packet(source, changes, client='agy'):
    return dict(format=API['FORMAT'], client=client, snapshot=source.pin,
                commentsSha256=source.notes_pin, changes=deepcopy(changes))


def inputs(snap, notes):
    raw = dump(snap).encode()
    notes['snapshot'] = sha256(raw).hexdigest()
    return raw, dump(notes).encode()


class Edits(unittest.TestCase):
    def test_browser_and_python(self):
        rows = []

        def run(name, ok=False, change=None, row=None, layer=None, doc=None, file=None, json_filter=None):
            snap, notes, ops = fixtures()
            d = snap['drawings'][0]['drawing']
            d.update(doc or {})
            d['rows'][0].update(row or {})
            d['layers'][0].update(layer or {})
            if change:
                ops[0].update(change)
            raw, data = inputs(snap, notes)
            body = dict(format=API['FORMAT'], client='codex', snapshot=sha256(raw).hexdigest(),
                        commentsSha256=sha256(data).hexdigest(), changes=ops)
            body.update(file or {})
            source = dump(body)
            if json_filter:
                source = json_filter(source)
            out = None
            with self.subTest(name=name):
                try:
                    ctx = core.Snapshot(raw, data)
                    checked = API['validate'](ctx, core.parse(source.encode()))
                    client = body["client"]
                    out = API['compile_groups'](ctx, {client:checked}, {n:client for n in checked}).decode()
                except core.Invalid:
                    if ok:
                        raise
                self.assertEqual(bool(out), ok)
                rows.append(dict(id=name, raw=raw.decode(), notes=data.decode(), packet=source, expected=out))

        run('normal', True)
        original = fixtures()[0]['drawings'][0]['drawing']
        layers = [*original['layers'], dict(name='A-NOTE',color=7,off=False,locked=False,style='Continuous'),
                  dict(name='A-GRID',color=7,off=False,locked=False,style='Continuous')]
        dim = F['row']('D', type='DIMENSION', layer='A-NOTE', locked=True, measure=1900)
        axis = F['row']('E', layer='A-GRID', locked=True)
        def annotated(**change):
            return dict(layers=layers, rows=[*original['rows'],dict(dim,**change),axis])
        run('unchanged dimension and axis', True, doc=annotated())
        run('unlocked dimension', doc=annotated(locked=False))
        run('dimension on unrelated layer', doc=annotated(layer='门窗'))
        run('unmeasured dimension', doc=annotated(measure=None))
        run('partial dimension', doc=annotated(partial=True))
        run('guarded dimension', doc=annotated(partial=True, guard='proxy:DIMENSION'))
        run('CAD rejected dimension', doc=dict(annotated(),trialBlock='structure'))
        for target in (axis,dim):
            run('edit locked '+target['type'],doc=dict(layers=layers,
                rows=[dict(target,h='A'),*original['rows'][1:]]))
        for client in ('generic', 'other', 'a', 'model-v4_2', 'agy-2', 'x'*32):
            run('client '+client, True, file={'client':client})
        for i, client in enumerate(('', 'both', 'prototype', '__proto__', 'X', 'x'*33, 'x\n', 'x\x00', 'a/b',
                                    'a\\b', 'z.a', 'a b', 'a:b', '中文', '2x', '_x', None, 1, True, ['agy'], {})):
            run('invalid client '+str(i), file={'client':client})
        for reason in core.TRIAL_BLOCKS:
            run('whole sheet '+reason,doc={'trialBlock':reason})
            run('other sheet '+reason,True,doc={'trialBlock':reason},file={'changes':[fixtures()[2][1]]})
        for k,reason in enumerate([None,'',False,True,1,[],{},'ok','constructor','__proto__','FORMAT']):
            run('invalid trial block '+str(k),doc={'trialBlock':reason})
        right=fixtures()[0]['drawings'][0]['drawing']['rows']
        right[1]['parts'][0][6]=2
        run('right aligned text',doc={'rows':right})
        run('static block without base point', row={'placement':None})
        run('one item', True, file={'changes':[fixtures()[2][-1]]})
        run('integer edge', True, change={'by':[1000000000,-1]})
        run('unit mismatch', doc={'unit':'Meters'})
        run('unknown unit', doc={'unit':'mm'})
        run('protected', row={'partial':True,'locked':True,'guard':'nested-proxy:TCH_WALL','placement':None})
        mixed=fixtures()[0]['drawings'][0]['drawing']['rows']
        mixed.append(F['row']('AA',type='ACAD_PROXY_ENTITY',locked=True,partial=True,parts=[]))
        run('legacy mixed sheet',doc={'rows':mixed})
        mixed[-1]['guard']='proxy:TCH_WALL'
        run('unselected proxy on same sheet',doc={'rows':mixed})
        run('unselected proxy on other sheet',True,doc={'rows':mixed},file={'changes':[fixtures()[2][1]]})
        for kind in ('INSERT','DIMENSION','TCH_WALL'):
            mixed[-1]=F['row']('AA',type=kind,partial=True)
            run('unselected '+kind,doc={'rows':mixed})
        run('forged metadata', row={'guard':'native:TCH_WALL'})
        run('invalid guard', row={'guard':'proxy:TCH/UNK','partial':True,'locked':True,'placement':None})
        for what, patch in [('partial',{'partial':True}),('locked',{'locked':True}),('kind',{'type':'SPLINE','placement':None})]:
            run('object '+what, row=patch)
        for k in ('off','locked'):
            run('layer '+k,layer={k:True})
        for name, bad in [('base',{'base':'0'*64}), ('any command',{'command':'save'}),
                          ('graph',{'sheet':'other.dwg'}), ('target',{'number':2}),
                          ('handle',{'handle':'B'}), ('lowercase handle',{'handle':'a'}),
                          ('number',{'number':True}), ('type',{'op':'erase'}),
                          ('missing displacement',{'by':[]}), ('zero',{'by':[0,0]}),
                          ('wrong dimension',{'by':[0,0,1]}), ('rounding',{'by':[0,.5]}),
                          ('bool',{'by':[0,True]}), ('range',{'by':[0,1000000001]})]:
            run(name,change=bad)
        for key,value in [('client','constructor'),('commentsSha256','1'*64),('snapshot','b'*64),
                          ('format','plotnib/1'),('path','abc'),('changes',[]),
                          ('changes',fixtures()[2]*2),('changes',[None])]:
            run('packet '+key,file={key:value})
        for i,value in enumerate(['会议室','a\nb',' room','%<x>%','中文%%','{abc}','\\x','\u202e','x'*241,'😺'*121,'\ufeff房间']):
            run('text '+str(i),file={'changes':[{**fixtures()[2][2],'text':value}]})
        run('duplicate key',json_filter=lambda s:s.replace('"client":','"client":"agy","client":'))
        run('hidden error in unchosen group',json_filter=lambda s:s.replace('"handle":"B"','"handle":"A"'))
        run('setText on a block',file={'changes':[dict(number=1,sheet='plan.dwg',op='setText',handle='A',text='a')]})
        subprocess.run(['node',str(Path(__file__).with_name('check_edits.cjs'))],
                       check=True,input=dump(rows).encode(),timeout=30)

    def test_refusals_survive_projection_and_cannot_be_removed_from_selection(self):
        for reason in core.TRIAL_BLOCKS:
            snap,notes,ops=fixtures()
            snap['drawings'][0]['drawing']['trialBlock']=reason
            raw,comments=inputs(snap,notes)
            ctx=core.Snapshot(raw,comments)
            packed=API['selected']['_encode'](ctx)
            for client in ('agy','codex','generic','local-v3_4'):
                result=API['selected']['Selected'](packed,sha256(packed).hexdigest(),client)
                for obj in (ctx,result):
                    t1,t2=obj.comments[0]['targets']
                    self.assertIs(t1['trialBlocked'],True)
                    self.assertEqual(t1['trialBlock'],reason)
                    self.assertNotIn('trialBlocked',t2)
                    self.assertNotIn('trialBlock',t2)
                with self.assertRaisesRegex(core.Invalid,core.TRIAL_BLOCKS[reason][:6]):
                    API['validate'](ctx,packet(ctx,ops,client))
                self.assertTrue(API['validate'](ctx,packet(ctx,ops[1:2],client)))
            for bad in (None,'',False,{},'pass','format '):
                forged=core.parse(packed)
                if bad is None:del forged['sheets'][0]['trialBlocked']
                else:forged['sheets'][0]['trialBlock']=bad
                data=dump(forged).encode()
                with self.assertRaises(core.Invalid):
                    API['selected']['Selected'](data,sha256(data).hexdigest())

    def test_exact_label_is_local(self):
        snap,notes,ops=fixtures()
        label=snap['drawings'][0]['drawing']['rows'][1]
        for original in ['a'*161, 'D:/private/room']:
            label['text']=label['parts'][0][5]=original
            ctx=core.Snapshot(*inputs(snap,notes))
            display=ctx.project_row('plan.dwg','B')['text']
            self.assertNotEqual(display,original)
            with self.assertRaises(core.Invalid):
                API['validate'](ctx,packet(ctx,[{**ops[2],'text':original}]))
            API['validate'](ctx,packet(ctx,[{**ops[2],'text':display}]))

    def test_explicit_groups(self):
        snap, notes, ops = fixtures()
        raw, data = inputs(snap, notes)
        ctx = core.Snapshot(raw, data)
        with tempfile.TemporaryDirectory() as t:
            folder = Path(t)
            view, doc = folder/'view.json', folder/'notes.json'
            view.write_bytes(raw)
            doc.write_bytes(data)
            argv = ['--snapshot',str(view),'--comments',str(doc)]
            rec = GEN['prepare'](view,doc,folder,'both')
            work = Path(rec['workspace'])
            for who in ('agy','codex'):
                ret = packet(ctx,ops,who)
                if who=='codex':
                    ret['changes'][2]['text']='研讨室'
                template = json.loads((work/f'edits-{who}.template.json').read_bytes())
                self.assertEqual(template,{**ret,'changes':[]})
                path = work/f'edits-{who}.json'
                path.write_bytes(dump(ret).encode())
                argv += ['--'+who,str(path)]
            pick = ['--take','codex','2','--take','agy','1']
            self.assertEqual(GEN['verify'](work,rec['sha256'],'both'),rec)
            output = API['main'](argv+pick)
            self.assertEqual(output,subprocess.check_output([sys.executable,'-I','-B',str(TOOLS/'edits.py'),*argv,*pick]))
            pack = json.loads(output)
            self.assertEqual(pack['project'],ctx.project)
            self.assertEqual(pack['drawings'][0]['plan']['operations'][1]['text'],'研讨室')
            self.assertEqual(pack['drawings'][1]['plan']['operations'][0]['op'],'copy')
            for args in [argv+pick+['--take','agy','2'],argv+['--take','codex','3'],argv+['--take','agy','01']]:
                with self.assertRaises(core.Invalid):
                    API['main'](args)
            path.write_bytes(dump(packet(ctx,ops,'agy')).encode())
            with self.assertRaises(core.Invalid):
                API['main'](argv+pick)
            with self.assertRaises(GEN['Invalid']):
                GEN['verify'](work,rec['sha256'],'both')
            doc.write_bytes(data+b'\n')
            with self.assertRaises(core.Invalid):
                API['main'](argv[:6]+['--take','agy','1'])

    def test_no_cross_client_overlap(self):
        snap,notes,ops=fixtures()
        notes['comments'][1]['targets'][0]['handles'].append('A')
        ctx=core.Snapshot(*inputs(snap,notes))
        a=API['validate'](ctx,packet(ctx,ops[:1]))
        b=API['validate'](ctx,packet(ctx,[{**ops[0],'number':2}],'codex'))
        with self.assertRaises(core.Invalid):
            API['compile_groups'](ctx,{'agy':a,'codex':b},{1:'agy',2:'codex'})

    def test_single_optional_cross_review_and_workspace_binding(self):
        snapshot, comments, ops = fixtures()
        raw, notes = inputs(snapshot, comments)
        source = core.Snapshot(raw, notes)
        with tempfile.TemporaryDirectory() as directory:
            root = Path(directory)
            view, doc = root/'view.json', root/'notes.json'
            view.write_bytes(raw)
            doc.write_bytes(notes)
            base = ['--snapshot', str(view), '--comments', str(doc)]
            cfg = GEN['prepare'](view, doc, root, 'local-a')
            work = Path(cfg['workspace'])
            first = work/'edits-local-a-2.json'
            template = json.loads((work/'handoff.json').read_bytes())['templates']['edits']
            template['changes'] = ops
            first.write_bytes(b'\xef\xbb\xbf' + dump(template).encode())
            self.assertEqual(GEN['verify'](work, cfg['sha256'], 'local-a'), cfg)
            second, third, duplicate = root/'b.json', root/'c.json', root/'other.json'
            second.write_bytes(dump(packet(source, [{**ops[2], 'text':'办公室'}], 'generic')).encode())
            third.write_bytes(dump(packet(source, ops, 'agy')).encode())
            duplicate.write_bytes(dump(packet(source, ops[2:], 'local-a')).encode())
            one = ['--proposal', str(first)]
            two = ['--proposal', str(second)]
            three = ['--agy', str(third)]
            full = API['main'](base + one)
            self.assertEqual(full, subprocess.check_output([sys.executable, '-I', '-B', str(TOOLS/'edits.py'),
                                                            *base, *one], timeout=20))
            self.assertEqual(full, API['main'](base + three))
            self.assertEqual(full, API['main'](base + one + ['--take','local-a','1','--take','local-a','2']))
            part = json.loads(API['main'](base + one + ['--take','local-a','2']))
            self.assertEqual(len(part['drawings']), 1)
            self.assertEqual(len(part['drawings'][0]['plan']['operations']), 1)
            choose = ['--take','local-a','1','--take','generic','2']
            pair = API['main'](base + one + two + choose)
            self.assertEqual(pair, API['main'](base + three + two + one + choose))
            self.assertEqual(json.loads(pair)['drawings'][0]['plan']['operations'][1]['text'], '办公室')
            for bad in ([], one+two, one+three, one+one+choose, one+['--proposal',str(duplicate),'--take','local-a','1'],
                        three+['--proposal',str(third),'--take','agy','1'], ['--codex',str(first)],
                        one+two+choose+['--take','local-a','2'], one+two+['--take','generic','1'],
                        one+two+['--take','unknown','1'], one+['--take','local-a','01']):
                with self.subTest(args=bad), self.assertRaises(core.Invalid):
                    API['main'](base+bad)
            # Even a non-selected proposal must match the original packet and pass all restrictions.
            second.write_bytes(dump(packet(source, [{**ops[2], 'text':'{invalid}'}], 'generic')).encode())
            with self.assertRaises(core.Invalid):
                API['main'](base + one + two + ['--take','local-a','1'])
            first.write_bytes(dump(dict(template, client='local-a-2')).encode())
            with self.assertRaises(GEN['Invalid']):
                GEN['verify'](work, cfg['sha256'], 'local-a')


if __name__=='__main__':
    unittest.main()
