"""Native AutoCAD tests. Only edit isolated copies of the supplied stock metric template."""
import argparse
from hashlib import sha256
import gzip
import json
import math
import os
from pathlib import Path
import shutil
import subprocess
import sys
import tempfile
sys.path.insert(0, str(Path(__file__).resolve().parent))
import host

def read_journal(file):
    entries=[]
    with file.open('rb') as f:
        parent=''
        while header:=f.read(76):
            host.check(len(header)==76 and header[:4]==b'DTJ1','invalid journal frame')
            data=f.read(int(header[4:12],16))
            digest=sha256(data).hexdigest()
            host.check(digest==header[12:].decode('ascii'),'journal hash mismatch')
            e=json.loads(gzip.decompress(data))
            host.check(e['Number']==len(entries)+1 and e['Parent']==parent,'broken step order')
            parent=digest
            entries.append(e)
    return entries

def tasks(dwg,n):
    files=list(dwg.parent.glob(f'.plotnib/*/tasks/task-v{n:04}-*.json'))
    host.check(len(files)==1,'expected one unambiguous snapshot for '+str(n))
    result=json.loads(files[0].read_bytes())
    host.check(result['sha']==host.chain(dwg)[n-1]['Sha256'],'snapshot is stale')
    return {r['h']:r for r in result['rows']}

def moving(key,dx):
    return f'(command "_.MOVE" (handent "{key}") "" "_non" (list 0.0 0.0) "_non" (list {dx:.3f} 0.0))'

def main():
    args=argparse.ArgumentParser(description=__doc__)
    args.add_argument('--acad-root',type=Path,required=True)
    args.add_argument('--template',type=Path,required=True)
    args.add_argument('--local-build',action='store_true',help='test the verified build instead of the installed DLL')
    opts=args.parse_args()
    exe=(opts.acad_root/'accoreconsole.exe').resolve(strict=True)
    template=opts.template.resolve(strict=True)
    host.check(os.name=='nt' and template.name.lower()=='acadiso.dwt','stock acadiso.dwt on Windows required')
    initial=host.digest(template)
    td=Path(tempfile.mkdtemp(prefix='plotnib-work-')).resolve()
    print('Isolated template trial',td,flush=True)
    host.check(not str(td).startswith('\\\\') and not any(c in str(td) for c in '\r\n"'), 'local directory required')
    if opts.local_build:
        host.LOAD='(command "_.NETLOAD" (strcat (getvar "DWGPREFIX") "PlotNib.dll"))'
        dll=host.ROOT/'build/PlotNib.bundle'/host.DLL
        listed=(host.ROOT/'build/bundle.sha256').read_text(encoding='utf-8-sig').splitlines()
        host.check(host.digest(dll).upper()+'  '+str(host.DLL) in listed,'rebuild first')
    else:
        host.check_bundle()
    def copy(name,original):
        folder=td/name
        folder.mkdir()
        if opts.local_build:shutil.copyfile(dll,folder/'PlotNib.dll')
        d=folder/'model.dwg'
        shutil.copyfile(original,d)
        return d
    def run(dwg,tag,commands):
        s=host.run(exe,dwg,tag,commands+['(princ "\\nDT_FINISH")'])
        host.check('DT_FINISH' in s,'command sequence failed in '+str(dwg.parent)+'/'+tag+'.log')
        return s
    def save(title):
        return ['DWGCOMMIT',title,'DWGCONTEXT']
    fixture=copy('empty',template)
    plan=fixture.parent/'plan.json'
    source=json.loads((host.ROOT/'examples/study.json').read_bytes())
    source['operations'].append(dict(op='circle',layer='0',center=[500,4000],radius=100))
    plan.write_text(json.dumps(source),encoding='utf8')
    run(fixture,'initial',['DWGTRACK','DWGAPPLY',str(plan),'APPLY','DWGCONTEXT'])
    start=tasks(fixture,2)
    bytype={v['type']:k for k,v in start.items()}
    shape,line,arc,text,circle=[bytype[k] for k in ['LWPOLYLINE','LINE','ARC','TEXT','CIRCLE']]
    d=copy('workspace',fixture)
    actions=[moving(shape,120),f'(command "_.ERASE" (handent "{line}") "")',
             f'(command "_.COPY" (handent "{circle}") "" "_non" (list 0.0 0.0) "_non" (list 500.0 0.0))',
             '(if (= (logand (getvar "CMDACTIVE") 1) 1) (command ""))',
             f'(command "_.MIRROR" (handent "{arc}") "" "_non" (list 2100.0 0.0) "_non" (list 2100.0 1000.0) "_No")',
             moving(text,-100)]
    trial=run(d,'workflow',['DWGTRACK']+actions+['DWGWORK','DWGSTEP','2','ALL','APPLY']+save('Furniture'))
    host.check('PLOTNIB_WORK 5' in trial and 'PLOTNIB_EDIT 1' in trial,'missing intermediate steps')
    out=tasks(d,2)
    host.check(len(out)==7 and out[line]==start[line] and out[text]!=start[text] and out[shape]!=start[shape],
               'local restore changed other edits')
    steps=read_journal(next(d.parent.glob('.plotnib/*/work/*.dtj')))
    host.check(len(steps)==6 and [x['Command'] for x in steps[:5]]==['MOVE','ERASE','COPY','MIRROR','MOVE'],'bad sequence')
    reopened=run(d,'again',['DWGDETAIL','2','DWGTRACE',line,'DWGWORK','DWGCONTEXT'])
    host.check('PLOTNIB_DETAIL 6' in reopened and 'PLOTNIB_TRACE 2' in reopened and 'PLOTNIB_WORK 0' in reopened,'reopen trace')
    d=copy('draft',fixture)
    draft=run(d,'nosave',['DWGTRACK']+[moving(line,1) for _ in range(120)]+['DWGWORK'])
    host.check('PLOTNIB_WORK 120' in draft and len(host.chain(d))==1 and host.digest(d)==host.digest(fixture),'unexpected save')
    j=next(d.parent.glob('.plotnib/*/work/*.dtj'))
    host.check(len(read_journal(j))==120,'dropped steps')
    print('120 unsaved moves',j.stat().st_size,'journal bytes')
    run(d,'recover',['DWGRESUME','1','ALL','APPLY']+save('Recovered'))
    host.check(math.isclose(tasks(d,2)[line]['parts'][0][1]-start[line]['parts'][0][1],120),'recovered wrong geometry')
    d=copy('group',fixture)
    run(d,'stage',['DWGTRACK',moving(shape,100),moving(line,50),'DWGSTASH',shape,'STORE','other']+
        save('First')+['DWGUNSTASH','1','ALL','APPLY']+save('Second'))
    first,second=tasks(d,2),tasks(d,3)
    host.check(first[shape]==start[shape] and first[line]!=start[line] and second[shape]!=first[shape] and first[line]==second[line],
               'selective commit and stash')
    run(d,'backport',[moving(circle,30),'DWGREVERT','3','ALL','APPLY']+save('Undo')+['DWGPICK','3','ALL','APPLY']+save('Pick'))
    undone,picked=tasks(d,4),tasks(d,5)
    host.check(undone[shape]==start[shape] and picked[shape]==second[shape] and undone[circle]==picked[circle]!=start[circle],
               'backport touched unrelated object')
    conflict=run(d,'conflict',[moving(line,7),'DWGSTEP','1','ALL','CANCEL','DWGWORK'])
    host.check('PLOTNIB_WORK 1' in conflict and len(host.chain(d))==5,'cancel wrote to file')
    ai=d.parent/'collab.json'
    ai.write_text(json.dumps(dict(format='plotnib/1',title='team edit',base=host.digest(d),operations=[
        dict(op='move',handle=line,by=[140,0]),dict(op='move',handle=circle,by=[20,0])])),encoding='utf8')
    msg=run(d,'team',[moving(line,18),'DWGAIMERGE',str(ai),'ALL','APPLY']+save('Team'))
    team=tasks(d,6)
    host.check('ready=1 conflict=1' in msg and math.isclose(team[line]['parts'][0][1]-picked[line]['parts'][0][1],18)
               and math.isclose(team[circle]['parts'][0][1]-picked[circle]['parts'][0][1],20),'AI merge conflict')
    d=copy('partial',fixture)
    work=run(d,'partial',['DWGTRACK']+actions+['DWGCHANGES','DWGPART',shape+','+text,'COMMIT','Selected','DWGCHANGES'])
    host.check('PLOTNIB_NET 5' in work and 'PLOTNIB_PART 2 pending=3' in work and 'PLOTNIB_NET 3' in work,'partial commit')
    host.check(len(host.chain(d))==2 and len(list(d.parent.glob('.plotnib/*/shelves/*.dtj')))==1,'partial recovery shelf')
    run(d,'next',['DWGCONTEXT','DWGRESUME','1','ALL','APPLY','DWGFIX','2','Rest','DWGCONTEXT'])
    one,two=tasks(d,2),tasks(d,3)
    host.check(len(one)==5 and one[shape]!=start[shape] and one[text]!=start[text] and one[line]==start[line] and
               len(two)==6 and line not in two and one[text]==two[text] and one[shape]==two[shape],'saved and unsaved partitions')
    correction=host.chain(d)[-1]
    host.check(correction['Action']=='修正' and correction['Source']==correction['Parent'],'correction history')
    cancel=run(d,'cancel',[moving(shape,16),moving(circle,-11),'DWGPART',shape,'CANCEL','DWGCHANGES'])
    host.check('PLOTNIB_NET 2' in cancel and len(host.chain(d))==3,'partial cancel saved a file')
    check=run(d,'check',['DWGLOG','DWGVERIFY'])
    host.check('PLOTNIB_LOG 3' in check and 'PLOTNIB_VERIFY 3 issues=0' in check,'local ledger or disk verification failed')
    # Core Console cannot close its own input DWG. Use the production history
    # code between processes, on a closed self-created fixture inside this run.
    helper=td/'ClosedFixture.exe'
    csc=Path(os.environ['WINDIR'])/'Microsoft.NET/Framework64/v4.0.30319/csc.exe'
    subprocess.run([str(csc),'/nologo','/codepage:65001','/target:exe','/out:'+str(helper),
                    '/reference:System.Runtime.Serialization.dll',str(host.ROOT/'src/History.cs'),
                    str(host.ROOT/'tests/ClosedFixture.cs')],check=True,cwd=td,timeout=50)
    def switch(drawing,number):
        subprocess.run([str(helper),drawing.parent.name,str(number)],check=True,cwd=td,timeout=30)
        chain=host.chain(drawing)
        host.check(chain[-1]['Sha256']==chain[number-1]['Sha256'],'switch loaded incorrect version')
    d=copy('branches',fixture)
    run(d,'first',['DWGTRACK','DWGBRANCH','variant',moving(line,125)]+save('Position'))
    switch(d,1)
    run(d,'abort',['DWGMERGE','3','ALL','APPLY','DWGSTEP','1','ALL','APPLY',moving(text,72)]+save('Text only'))
    host.check(not host.chain(d)[4].get('Merged') and tasks(d,5)[line]==start[line],'phantom parent after undoing merge')
    run(d,'rerun',['DWGMERGE','3','ALL','APPLY',moving(shape,22)]+save('Main with furniture'))
    hist=host.chain(d)
    host.check(hist[5].get('Merged')==hist[3]['Parent'] and tasks(d,6)[line]==tasks(d,3)[line] and
               tasks(d,5)[text]==tasks(d,6)[text] and tasks(d,6)[shape]!=start[shape],'missing source on retry')
    switch(d,3)
    run(d,'edit',[moving(circle,90)]+save('More changes'))
    switch(d,6)
    again=run(d,'again',['DWGMERGE','8','ALL','APPLY']+save('Second merge')+['DWGVERIFY'])
    host.check('ready=1 conflict=0' in again and tasks(d,10)[circle]==tasks(d,8)[circle] and
               tasks(d,10)[line]==tasks(d,6)[line] and 'PLOTNIB_VERIFY 10 issues=0' in again,'wrong second merge base')
    d=copy('births',fixture)
    def duplicate(key,dx):
        return [f'(command "_.COPY" (handent "{key}") "" "_non" (list 0.0 0.0) "_non" (list {dx:.1f} 0.0))',
                '(if (= (logand (getvar "CMDACTIVE") 1) 1) (command ""))']
    run(d,'one',['DWGTRACK','DWGBRANCH','variant']+duplicate(circle,650)+save('First copy'))
    born,=set(tasks(d,3))-set(start)
    switch(d,1)
    clash=run(d,'two',duplicate(line,430)+save('Other copy')+['DWGMERGE','3','+'+born,'RESOLVE']+save('Keep both'))
    extra,=set(tasks(d,6))-set(tasks(d,5))
    host.check('conflict=1' in clash and tasks(d,5)[born]==tasks(d,6)[born] and
               tasks(d,6)[extra]['parts']==tasks(d,3)[born]['parts'],'collision did not preserve both copies')
    switch(d,3)
    run(d,'more',[moving(born,123)]+save('Move original copy'))
    switch(d,6)
    moved=run(d,'repeat',['DWGMERGE','8','ALL','APPLY']+save('Move routed copy')+['DWGVERIFY'])
    host.check('PLOTNIB_VERIFY 10 issues=0' in moved and tasks(d,10)[born]==tasks(d,5)[born] and
               tasks(d,10)[extra]['parts']==tasks(d,8)[born]['parts'],'follow-up edited wrong object')
    print('PASS branches, uncommitted merge reversal, second parent, repeated merge and handle collisions')
    host.check(host.digest(template)==initial,'template changed')
    print('PASS work, undo, trace, deferred commit, recovery, shelves, backport, AI conflicts, partial commit and corrections')

if __name__=='__main__':main()
