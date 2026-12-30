"""Pinned review -> bounded proposal -> audited sibling worktree. Never merge here."""
from concurrent.futures import ThreadPoolExecutor
from hashlib import sha256
import json
import os
from pathlib import Path
import re
import secrets
import sqlite3
import stat
import subprocess
import sys
import tempfile
import threading
import time

HERE=Path(__file__).resolve().parent
ROOT=HERE.parents[1]
sys.path.insert(0,str(HERE.parent/'set-comments'))
import selected
import assistants
import cad_edit
from assistants import require

def digest(data):
    return sha256(data).hexdigest()

def real_file(path):
    info=path.lstat()
    require(path.resolve()==path and stat.S_ISREG(info.st_mode) and info.st_nlink==1 and
            not getattr(info,"st_file_attributes",0)&1024 and 6<info.st_size<=128*1024*1024,
            "需要本机独立图纸，不能是链接，单图不超过 128 MiB。")
    return path.read_bytes()


def publisher(folder):
    compiler=Path(os.environ['WINDIR'])/'Microsoft.NET/Framework64/v4.0.30319/csc.exe'
    names='History Changes Journal Ledger Project ProjectRestore Worktrees ObjectLinks InheritedLinks'
    exe=folder/'publish.exe'
    command=[compiler,'/nologo','/utf8output','/codepage:65001','/platform:x64','/optimize+',
             '/reference:System.Runtime.Serialization.dll','/out:'+str(exe),HERE/'Publish.cs',
             *(ROOT/'src'/(n+'.cs') for n in names.split())]
    status=subprocess.run(command, capture_output=True, cwd=folder,timeout=60)
    require(status.returncode==0,'版本管理工具编译失败。请检查 .NET Framework 4.x 和发布包。')
    return exe


def publish(project,version,label,stage,expected):
    exe=publisher(stage)
    args=[exe,project,version,label,stage]
    for name,sha in expected.items():
        args.extend((name,sha))
    run=subprocess.run(args,cwd=stage,capture_output=True,timeout=180)
    require(run.returncode==0,run.stderr.decode('utf8','replace')[:500] or '版本校验失败。')
    path=project/'PlotNib副本'/label
    require(path.is_dir() and path.resolve()==path,'无法确认工作副本。')
    return path


def parse_reply(result,task,library):
    require(type(result) is dict and set(result)=={'message','operations'},'助手返回的字段不完整。')
    ops=result['operations']
    require(type(ops) is list and len(ops)<=500 and type(result['message']) is str and
            0<len(result['message'].strip())<=4000,'助手说明或操作数超限。')
    if task['mode']!='edit':
        require(not ops,'讨论、核查或交叉审阅不允许改图。')
    objects={(o['sheet'],o['handle']):o for o in task['objects']}
    for op in ops:
        require(type(op) is dict and all(type(op.get(k)) is str for k in ('sheet','handle','op')),
                '缺少图名、句柄或操作类型。')
        ref=objects.pop((op['sheet'],op['handle']),None)
        require(ref and not any(ref.get(k) for k in ('guard','locked','partial')),
                '存在选区外、重复或受保护的图元。')
        require(ref['unit']=='Millimeters' and ref['type'] in selected.core.TRIAL_TYPES,
                '请选择毫米模型空间的普通二维图元。')
        if op['op']=='setText':
            require(ref['type']=='TEXT' and not ref.get('textEditBlocked'),'不是可修改的单行文字。')
        if op['op']=='replaceBlock':
            require(ref['type']=='INSERT','仅能替换静态块参照。')
        if task['symbol']:
            require(op['op']=='replaceBlock' and op.get('symbol')==task['symbol'],'助手与用户选型不一致。')
        cad_edit._prepare([{k:v for k,v in op.items() if k!='sheet'}],library)
    return result


def task_input(selection,job,library):
    objects=[]
    for sheet in selection['sheets']:
        for row in sheet['objects']:
            item={k:v for k,v in row.items() if k not in ('h','sketch')}
            objects.append(dict(item,sheet=sheet['sheet'],handle=row['h'],unit=sheet['unit']))
    return dict(mode=job['mode'],goal=job['goal'],symbol=job['symbol'],objects=objects,
                notes=selection['comments'],previous=job.get('_prior'),
                symbols=[dict(id=k,label=v['label']) for k,v in library.items()])


class Queue:
    def __init__(self,project,raw,store,library=None,clients=None):
        self.project=project.absolute()
        self.raw=raw
        self.pin=digest(raw)
        require(len(raw)<=45*1024**2 and not re.search(b'[<>&]',raw),'快照含非法内容。')
        data=selected.core.parse(raw)
        require(data['format']==selected.core.VIEW and selected.core.matches(selected.core.HASH,data['project']),
                '请提供 DWGSETVIEW 快照。')
        self.version=data['project']
        self.store=store.absolute()
        self.store.mkdir(exist_ok=True,parents=True)
        require(self.store.resolve()==self.store and self.project.resolve()==self.project and
                '.plotnib' not in [x.lower() for x in self.store.parts],'不要在链接或历史目录内保存任务。')
        self.library=library or {}
        for key,item in self.library.items():
            require(selected.core.valid_client(key) and selected.core.label(item['label'],100),'图库索引无效。')
            actual=digest(real_file(Path(item['file'])))
            require(item.setdefault('sha256',actual)==actual,'图库文件与登记时不同。')
        self.clients=assistants.profiles(clients)
        self.lock=threading.RLock()
        self.pool=ThreadPoolExecutor(max_workers=1)
        dbfile=self.store/('review-'+self.pin[:16]+'.sqlite3')
        self.lease=dbfile.with_suffix('.lock').open('ab')
        try:
            if os.name=='nt':
                import msvcrt
                msvcrt.locking(self.lease.fileno(),msvcrt.LK_NBLCK,1)
            else:
                import fcntl
                fcntl.flock(self.lease,fcntl.LOCK_EX|fcntl.LOCK_NB)
        except OSError:
            self.lease.close()
            raise ValueError('这版会审已打开，请使用原窗口或先关闭旧服务。') from None
        if dbfile.exists():
            require(dbfile.resolve()==dbfile and dbfile.lstat().st_nlink==1,'任务数据库文件无效。')
        self.db=sqlite3.connect(dbfile,check_same_thread=False)
        self.db.execute("CREATE TABLE IF NOT EXISTS jobs (id TEXT PRIMARY KEY, data TEXT)")
        for j in self._read():
            if j['status'] in ('queued','running'):
                self.save(j,status='failed',message='上次连接已中断，请核对副本目录，再选择接续。')

    def close(self):
        self.pool.shutdown()
        self.db.close()
        self.lease.close()

    def _read(self):
        with self.lock:
            return [json.loads(r[0]) for r in self.db.execute('SELECT data FROM jobs ORDER BY rowid DESC LIMIT 30')]

    def get(self,id):
        require(type(id) is str and re.fullmatch('[0-9a-f]{12}',id),'无效任务编号。')
        with self.lock:
            row=self.db.execute('SELECT data FROM jobs WHERE id=?',(id,)).fetchone()
        require(row,'任务不存在。')
        return json.loads(row[0])

    @staticmethod
    def public(job):
        return {k:v for k,v in job.items() if not k.startswith('_')}

    def state(self):
        return dict(jobs=[self.public(j) for j in self._read()],
                    clients=[assistants.model_api.public(k,v) for k,v in self.clients.items()],
                    symbols=[dict(id=k,label=v['label']) for k,v in self.library.items()])

    def save(self,j,**fields):
        with self.lock,self.db:
            j.update(fields)
            self.db.execute('INSERT INTO jobs VALUES (?,?) ON CONFLICT(id) DO UPDATE SET data=excluded.data',
                            (j['id'],selected.core.compact(j)))

    def action(self,b):
        require(type(b) is dict,'请求无效。')
        with self.lock:
            action=b.get('action')
            require(action in ('submit','accept','resume','undo'),'未知任务。')
            require(sum(j['status'] in ('running','queued') for j in self._read())<4,'已有任务正在处理，请稍后提交。')
            parent=None if action=='submit' else self.get(b['id'])
            require(not parent or parent['status'] not in ('queued','running'),'上一个任务尚未结束。')
            comments=parent['_comments'] if parent else b['comments']
            require(type(comments) is str,'需要本次会审意见。')
            snapshot=selected.core.Snapshot(self.raw,comments.encode())
            selection=json.loads(selected._encode(snapshot))
            targets=[dict(sheet=s['sheet'],handles=[o['h'] for o in s['objects']]) for s in selection['sheets']]
            fields=parent if action in ('accept','undo') else b
            client=fields['client']
            reviewer=fields.get('reviewer','')
            mode=parent['mode'] if parent else b['mode']
            symbol=fields.get('symbol','')
            goal=fields.get('goal','')
            require(type(goal) is str and len(goal)<=2000 and type(symbol) is str and
                    (not symbol or symbol in self.library),'请检查目标文字或图库选项。')
            require(mode in ('edit','review','discuss') and client in self.clients and
                    (not reviewer or reviewer in self.clients and reviewer!=client),'请选择不同的助手。')
            sampling=None
            if 'sampling' in b:
                require(action in ('submit','resume') and mode=='discuss' and client!='local',
                        '仅方案讨论支持创意采样。')
                sampling=assistants.model_api.settings(client,self.clients[client],b['sampling'],
                          (parent or {}).get('sampling',{}).get('angle'))
            j=dict(id=secrets.token_hex(6),client=client,reviewer=reviewer,mode=mode,goal=goal,symbol=symbol,
                   title=selection['comments'][0]['text'][:100],
                   parent=parent['id'] if parent else '',targets=targets,created=int(time.time()),
                   status='queued',message='等待处理',review='',changes=[],output='',files=[],accepted=None,
                   _comments=comments,_ops=[],_action=action)
            if sampling:
                j['sampling']=sampling
            if action=='resume':
                j['_prior']=dict(client=parent['client'],goal=parent['goal'],message=parent.get('_summary',''),
                                 operations=parent['_ops'],review=parent['review'])
            if action in ('accept','undo'):
                require(parent['status']=='done' and parent['_ops'],'请选择已生成工作副本的修改。')
                indices=b['indices'] if action=='accept' else []
                require(type(indices) is list and (indices or action=='undo') and
                        all(type(n) is int and 0<=n<len(parent['_ops']) for n in indices) and
                        len(indices)==len(set(indices)), '请选择有效的修改序号。')
                j['accepted']=sorted(indices)
                j['_ops']=[parent['_ops'][n] for n in sorted(indices)]
                j['_pins']=parent['_pins']
            self.save(j)
            result=self.public(j)
            self.pool.submit(self.run,j,selection)
            return result

    def run(self,j,selection):
        try:
            task=task_input(selection,j,self.library)
            if j['accepted'] is None:
                self.save(j,status='running',message='正在处理选区…')
                key=j['client']
                call={}
                if j.get('sampling'):
                    call['sampling']={k:j['sampling'][k] for k in ('angle','temperature')}
                plan=parse_reply(assistants.invoke(key,self.clients[key],task,**call),task,self.library)
                ops=plan['operations']
                self.save(j,_summary=plan['message'],_ops=ops,
                          _pins={k:v['sha256'] for k,v in self.library.items()})
                reviewer=j['reviewer']
                if reviewer:
                    self.save(j,message='正在进行可选交叉审阅…')
                    second=dict(task,mode='review',proposal=plan)
                    try:
                        check=parse_reply(assistants.invoke(reviewer,self.clients[reviewer],second),second,self.library)
                        self.save(j,review=check['message'])
                    except Exception:
                        self.save(j,review='第二位助手没有完成核查，未将其意见计入结果。')
                if not ops:
                    self.save(j,status='needs_input' if j['mode']=='edit' else 'done',message=plan['message'])
                    return
            else:
                parse_reply(dict(message="复核",operations=j['_ops']),task,self.library)
            self.save(j,status='running',message='正在生成独立副本并用 AutoCAD 重开核对…')
            self.render(j,selection)
        except Exception as exc:
            msg=str(exc) if isinstance(exc,(ValueError,RuntimeError)) else type(exc).__name__
            self.save(j,status='failed',message='任务未完成。'+msg[:600])

    def render(self,j,selection):
        grouped={}
        for op in j['_ops']:
            grouped.setdefault(op['sheet'],[]).append({k:v for k,v in op.items() if k!='sheet'})
            if op['op']=='replaceBlock':
                key=op['symbol']
                require(self.library[key]['sha256']==j['_pins'][key],"图库已变化，请重新提交。")
        changes={}
        expected={}
        sheets={s['sheet']:s for s in selection['sheets']}
        with tempfile.TemporaryDirectory(prefix='dt-stage-') as scratch:
            stage=Path(scratch)
            for name,ops in grouped.items():
                sheet=sheets[name]
                # Older snapshots may classify a whole sheet as format / structure
                # (e.g. dimensions). Live validates the selected objects in CAD itself.
                require(sheet.get('trialBlock') in (None,'format','structure') and
                        (not sheet.get("trialBlocked") or sheet.get("trialBlock")),
                        '此图受保护、单位不符或尚未核实。')
                require(Path(name).name==name and name.lower().endswith('.dwg') and ':' not in name,'非法图名。')
                src=self.project/name
                require(digest(real_file(src))==sheet['base'],'主稿已发生变化，请重新导出会审快照。')
                result=cad_edit.apply(src,stage/name,ops,self.library)
                require(result['base']==sheet['base'] and result['ok'],'底图校验失败。')
                expected[name]=result['sha256']
                for change in result['changes']:
                    changes[(name,change['handle'])]=dict(change,sheet=name)
            ordered=[changes[(o['sheet'],o['handle'])] for o in j['_ops']]
            label='AI-'+j['id']
            if not expected:
                expected={n:s['base'] for n,s in sheets.items()}
                output=publish(self.project,self.version,label,stage,{})
            else:
                output=publish(self.project,self.version,label,stage,expected)
        files=[dict(name=n,url='files/'+j['id']+'/'+str(i)) for i,n in enumerate(expected)]
        msg=('从起点生成了未改动的还原副本。' if not ordered else
             ('已按勾选项生成副本。' if j['accepted'] is not None else '已生成试改副本。')+
             f'已重开核对 {len(ordered)} 项修改。')
        self.save(j,status='done',changes=ordered,output=str(output),files=files,_hashes=expected,
                  message=msg+'主稿未变。'+j.get('_summary',''))

    def download(self,id,index):
        j=self.get(id)
        require(j['status']=='done' and 0<=index<len(j['files']),'文件不可用。')
        name=j['files'][index]['name']
        require(Path(name).name==name and name.lower().endswith('.dwg') and ':' not in name,'图名无效。')
        raw=real_file(self.project/'PlotNib副本'/('AI-'+id)/name)
        require(digest(raw)==j['_hashes'][name],'工作副本已更改，请在 CAD 核对。')
        return name,raw
