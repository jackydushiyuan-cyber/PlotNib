"""Integration test for local drawing sets and worktrees using the installed AutoCAD Core Console."""
from pathlib import Path
from hashlib import sha256
import sys, json, argparse, shutil, tempfile, math, os, subprocess
sys.path.insert(0,str(Path(__file__).resolve().parent))
import host
from host import check, digest, chain, drawing_folder
from workflows import moving

def sets(directory):
    log=directory/'.plotnib/project/log'
    entries=[]
    key=''
    for i,rec in enumerate(sorted(log.glob('*.json')),1):
        v=json.loads(rec.read_bytes())
        check(v['Number']==i and v['Parent']==key and v['Format']=='plotnib/project/1','invalid project stamp')
        key=digest(rec)
        check(rec.stem==f'{i:08}-{key}','wrong project checksum')
        v['id']=key
        for m in v['Sheets']:
            sheet=directory/m['Name']
            index=drawing_folder(sheet)/'log'/('{:08}-{}.json'.format(m['Version'],m['Id']))
            r=json.loads(index.read_bytes())
            check(r['Sha256']==m['Sha'] and r['Bytes']==m['Bytes'] and digest(index)==m['Id'],'mismatched sheet')
        entries.append(v)
    for m in entries[-1]['Sheets']:chain(directory/m['Name'])
    return entries

def snapshot(sheet,number):
    found=list(drawing_folder(sheet).glob(f'tasks/task-v{number:04}-*.json'))
    check(len(found)==1,'no unambiguous DWGCONTEXT '+str(number))
    k=json.loads(found[0].read_bytes())
    check(k['sha']==chain(sheet)[number-1]['Sha256'],'snapshot at wrong version')
    return {r['h']:r for r in k['rows']}

def main():
    ap=argparse.ArgumentParser(description=__doc__)
    ap.add_argument('--acad-root',type=Path,required=True)
    ap.add_argument('--template',type=Path,required=True)
    ap.add_argument('--local-build',action='store_true')
    opts=ap.parse_args()
    template=opts.template.resolve(strict=True)
    check(os.name=='nt' and template.name.lower()=='acadiso.dwt','stock metric drawing only')
    exe=(opts.acad_root/'accoreconsole.exe').resolve(strict=True)
    source_sha=digest(template)
    root=Path(tempfile.mkdtemp(prefix='dt-set-')).resolve()
    print('Isolated project fixture',root,flush=True)
    if opts.local_build:
        host.LOAD='(command "_.NETLOAD" (strcat (getvar "DWGPREFIX") "PlotNib.dll"))'
        dll=host.ROOT/'build/PlotNib.bundle'/host.DLL
        listed=(host.ROOT/'build/bundle.sha256').read_text(encoding='utf-8-sig').splitlines()
        check(digest(dll).upper()+'  '+str(host.DLL) in listed,'rebuild first')
    else:host.check_bundle()
    def run(sheet,phase,commands,expected):
        if opts.local_build and not sheet.with_name('PlotNib.dll').exists():
            for artifact in [dll,dll.with_name('collaborate.html')]:shutil.copyfile(artifact,sheet.with_name(artifact.name))
        out=host.run(exe,sheet,phase,commands+['(princ "\\nSET_FINISHED")'])
        missing=[s for s in [*expected,'SET_FINISHED'] if s not in out]
        if missing:
            print('\n'.join(s for s in out.splitlines() if 'PlotNib' in s or 'PlotNib' in s or 'PLOTNIB_' in s)[-1600:],flush=True)
            raise RuntimeError('Missing '+str(missing)+' in '+str(sheet.parent/(phase+'.log')))
        print('PASS',phase,flush=True)
        return out
    seed=root/'blank'/'source.dwg'
    seed.parent.mkdir()
    shutil.copyfile(template,seed)
    plan=root/'trial.json'
    source=json.loads((host.ROOT/'examples/study.json').read_bytes())
    source['operations'].append(dict(op='circle',layer='0',center=[500,4000],radius=100))
    plan.write_text(json.dumps(source),encoding='utf8')
    run(seed,'seed',['DWGTRACK','DWGAPPLY',str(plan),'APPLY','DWGCONTEXT'],['PLOTNIB_APPLIED 5'])
    start=snapshot(seed,2);kinds={r['type']:key for key,r in start.items()}
    line,circle,outline=[kinds[x] for x in ('LINE','CIRCLE','LWPOLYLINE')]
    base=root/'team';base.mkdir()
    for i in range(1,6):shutil.copyfile(seed,base/f'A0{i}.dwg')
    first=base/'A01.dwg';second=base/'A02.dwg'
    run(first,'create',['DWGPINIT','ALL','CREATE','DWGPSTATUS','DWGWTNEW','1','AI','DWGPVERIFY'],
        ['PLOTNIB_PROJECT p0001 sheets=5','PLOTNIB_SET_STATUS p0001 changed=0 issues=0','PLOTNIB_TREE p0001','PLOTNIB_SET_VERIFY 1 sheets=5 issues=0 chunks=1'])
    tree=base/'PlotNib副本'/'AI';other=tree/first.name;other2=tree/second.name
    initial=sets(base)[0];check(sets(tree)[0]['Origin']==initial['id'],'no branch base')
    check(all(digest(base/m['Name'])==digest(tree/m['Name']) for m in initial['Sheets']),'bad clone')
    commit=lambda note:['DWGCOMMIT',note,'DWGCONTEXT']
    run(other,'remote',[moving(line,60),moving(circle,125)]+commit('office'),['PLOTNIB_COMMIT 2'])
    run(first,'stale',['DWGWTMERGE','1','DWGCHANGES'],['DWGPCOMMIT','PLOTNIB_NET 0'])
    check(digest(first)==digest(seed),'uncommitted worktree leaked')
    run(other2,'other-sheet',[moving(outline,445)]+commit('outline')+['DWGPCOMMIT','two sheets','DWGPVERIFY'],
        ['PLOTNIB_PROJECT p0002 sheets=5 changed=2','PLOTNIB_SET_VERIFY 2 sheets=5 issues=0'])
    check(sets(tree)[1]['Number']==2 and len(sets(base))==1,'set change mixed directories')
    run(first,'accept',[moving(outline,333),'DWGWTSTATUS','1','DWGWTDIFF','1','DWGWTMERGE','1','ALL','APPLY']+
        commit('local work and received')+['DWGWTMERGE','1','DWGPSTATUS'],
        ['PLOTNIB_TREE_STATUS p0002 changed=2','PLOTNIB_TREE_DIFF p0002','PLOTNIB_TREE_PATCH 2 base=v0001 source=v0002',
         'PLOTNIB_EDIT 2','PLOTNIB_COMMIT 2','PLOTNIB_TREE_CURRENT v0002','PLOTNIB_SET_STATUS p0001 changed=1 issues=0'])
    result=snapshot(first,2)
    check(result[line]==snapshot(other,2)[line] and result[circle]==snapshot(other,2)[circle] and result[outline]!=start[outline],'independent edits lost')
    check(chain(first)[-1]['Worktree'].startswith('wt:') and not chain(first)[-1].get('Merged'),'wrong receipt')
    run(second,'receive-second',['DWGWTMERGE','1','ALL','APPLY']+commit('second sheet')+['DWGPCOMMIT','integrated','DWGPDIFF','1','2',
        'DWGPEXPORT','2','review','DWGPRESTORE','1','DWGPVERIFY'],
        ['PLOTNIB_EDIT 1','PLOTNIB_PROJECT p0002 sheets=5 changed=2','PLOTNIB_SET_DIFF p0001 p0002 changed=2',
         'PLOTNIB_SET_EXPORT p0002','PLOTNIB_SET_PREVIEW 2','PLOTNIB_SET_VERIFY 2 sheets=5 issues=0'])
    check(snapshot(second,2)[outline]==snapshot(other2,2)[outline],'second drawing not applied')
    group=sets(base)
    clean=base/'PlotNib导出/review'
    check(len(list(clean.iterdir()))==5 and all(digest(clean/s['Name'])==s['Sha'] for s in group[1]['Sheets']),'export must contain exactly five verified DWGs')
    run(other,'follow-up',[moving(line,35)]+commit('remote 2')+['DWGPCOMMIT','one more'],['PLOTNIB_PROJECT p0003 sheets=5 changed=1'])
    run(first,'again',[moving(circle,21),'DWGWTMERGE','1','ALL','APPLY']+commit('again')+
        ['DWGPCOMMIT','next','DWGPVERIFY'],['PLOTNIB_TREE_PATCH 1 base=v0002 source=v0003','PLOTNIB_REVIEW 1 ready=1 conflict=0','PLOTNIB_SET_VERIFY 3 sheets=5 issues=0'])
    result=snapshot(first,3)
    check(result[line]==snapshot(other,3)[line] and result[circle]!=snapshot(other,3)[circle],'repeat merge lost subsequent human edit')
    run(other,'diverge',[moving(line,105)]+commit('remote 3')+['DWGPCOMMIT','conflict test'],['PLOTNIB_PROJECT p0004'])
    run(first,'conflict',[moving(line,-180),'DWGWTMERGE','1','ALL']+commit('keep local')+
        ['DWGPCOMMIT','local','DWGPVERIFY'],['PLOTNIB_REVIEW 1 ready=0 conflict=1','PLOTNIB_SET_VERIFY 4 sheets=5 issues=0'])
    check(not chain(first)[-1].get('Worktree') and math.isclose(snapshot(first,4)[line]['parts'][0][1]-result[line]['parts'][0][1],-180),
        'conflict overwrote a local change')
    run(first,'pages',['DWGPAGE','1','2','1','DWGPAGE','4','TREE','1','2','DWGPVERIFY'],
        ['PLOTNIB_SET_PAGE','PLOTNIB_SET_VERIFY 4 sheets=5 issues=0'])
    books=[]
    for file in (base/'.plotnib/project/reviews').glob('*.html'):
        body=file.read_text(encoding='utf8')
        doc=json.loads(body.split('id="dwg-session">',1)[1].split('</script>',1)[0])
        check(doc['format']=='plotnib/project-view/1' and str(root) not in body,'wrong format or leaked directory')
        check(all(x['related'] for x in doc['sheets']),'drawing lineage lost')
        books.append((len(doc['sheets']),sum('right' in x for x in doc['sheets'])))
    check(sorted(books)==[(1,1),(5,2)],'review set and single file selection')
    check(len(sets(base))==4 and len(sets(tree))==4,'history changed unexpectedly')
    print('PASS five DWGs, selective two-sheet receive, verified export, repeated sync, retained local conflict and original template')
    # Both files start with the same HANDSEED. Independent new entities cannot be
    # identified by their hex handle alone, including during the next receive.
    ours=base/'A03.dwg';theirs=tree/ours.name
    mirror=f'(command "_.MIRROR" (handent "{circle}") "" "_non" (list 2100.0 0.0) "_non" (list 2100.0 1000.0) "_No")'
    copy=[f'(command "_.COPY" (handent "{line}") "" "_non" (list 0.0 0.0) "_non" (list 430.0 0.0))',
          '(if (= (logand (getvar "CMDACTIVE") 1) 1) (command ""))']
    run(theirs,'mirror',[mirror]+commit('mirror')+['DWGPCOMMIT','mirrored circle'],['PLOTNIB_PROJECT p0005 sheets=5 changed=1'])
    born,=set(snapshot(theirs,2))-set(start)
    run(ours,'duplicate',copy+commit('local line')+['DWGWTMERGE','1','+'+born,'RESOLVE']+commit('keep both')+
        ['DWGPCOMMIT','both objects'],['PLOTNIB_REVIEW 1 ready=0 conflict=1','PLOTNIB_PROJECT p0005 sheets=5 changed=1'])
    local=snapshot(ours,2);combined=snapshot(ours,3)
    extra,=set(combined)-set(local)
    check(born in local and combined[born]==local[born] and combined[extra]['parts']==snapshot(theirs,2)[born]['parts'],
        'independent objects sharing one handle were overwritten')
    run(theirs,'move-new',[moving(born,123)]+commit('move mirror')+['DWGPCOMMIT','move mirror'],['PLOTNIB_PROJECT p0006'])
    run(ours,'routed',['DWGWTMERGE','1','ALL','APPLY']+commit('route move')+
        ['DWGPCOMMIT','received move','DWGPVERIFY'],['PLOTNIB_REVIEW 1 ready=1 conflict=0','PLOTNIB_SET_VERIFY 6 sheets=5 issues=0'])
    final=snapshot(ours,4)
    check(final[born]==local[born] and final[extra]['parts']==snapshot(theirs,3)[born]['parts'],'later receive changed wrong object')
    check(len(sets(base))==len(sets(tree))==6 and digest(template)==source_sha,'history or template changed unexpectedly')
    print('PASS COPY vs MIRROR at the same handle, keeping both, routing a follow-up move to the right object')
    # The console must never close a user's drawing. Exercise the storage layer
    # between sessions on these closed fixtures, then reopen the real DWGs.
    csc=Path(os.environ['WINDIR'])/'Microsoft.NET/Framework64/v4.0.30319/csc.exe'
    helper=root/'ClosedProject.exe'
    modules='History Changes Journal Ledger Project ProjectRestore Worktrees ObjectLinks InheritedLinks'.split()
    subprocess.run([str(csc),'/nologo','/codepage:65001','/target:exe','/out:'+str(helper),
                    '/reference:System.Runtime.Serialization.dll','/reference:System.Xml.Linq.dll',
                    *(str(host.ROOT/'src'/(m+'.cs')) for m in modules),str(host.ROOT/'tests/ClosedProject.cs')],
                   check=True,cwd=root,timeout=50)
    versions=sets(base)
    for mode,number,target,objects in [('rewind',7,versions[0],start),('redo',8,versions[5],final)]:
        subprocess.run([str(helper),mode],cwd=root,check=True,timeout=60)
        records=sets(base)
        check(len(records)==number and records[-1]['Restored']==target['id'],'invalid project restore record')
        check(all(digest(base/m['Name'])==m['Sha'] for m in target['Sheets']),'wrong bytes after project restore')
        check(all(len(chain(base/m['Name']))==1 for m in target['Sheets'][3:]),'unchanged sheet rewritten')
        run(ours,'reopen-'+mode,['DWGPSTATUS','DWGPVERIFY','DWGCONTEXT'],
            [f'PLOTNIB_SET_STATUS p{number:04} changed=0 issues=0',f'PLOTNIB_SET_VERIFY {number} sheets=5 issues=0','PLOTNIB_CONTEXT'])
        check(snapshot(ours,len(chain(ours)))==objects,'model changed on reopen after '+mode)
    check(len(sets(tree))==6 and digest(template)==source_sha,'rollback changed worktree or template')
    print('PASS closed project rewind and redo, CAD reopen, model geometry and five file digests')
if __name__=='__main__':main()
