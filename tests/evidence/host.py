"""Run WindowEvidenceTests in a disposable AutoCAD 2024 Core Console.

Use a trusted, blank acadiso.dwt or the archive of local test drawings. Each archived DWG is checked against
the digest in examples/window-review/observations.json before opening. Pass trusted
native DWG fixtures separately with --native for the optional proxy test.
No installation, registry writes, network service, or changes to CAD trust settings.
"""
import argparse
import hashlib
import json
import math
import os
from pathlib import Path
import re
import shutil
import subprocess
import sys
import uuid
import zipfile

PROJECT = Path(__file__).resolve().parents[2]
sys.path.insert(0, str(PROJECT / "tools"))
from core_console import run_console
OBSERVATIONS = PROJECT / 'examples/window-review/observations.json'

def require(ok, why):
    if not ok:
        raise RuntimeError(why)

def sha(path):
    return hashlib.sha256(path.read_bytes()).hexdigest()

def same(x,y):
    return math.isclose(x,y,rel_tol=0,abs_tol=.0001)

def run(folder, console, src, args, log, timeout=90):
    if Path(console).name.casefold() == "accoreconsole.exe":
        p = run_console([console, *src, *args], folder / log, timeout)
    else:
        with (folder/log).open('xb') as out:
            p = subprocess.run([str(console), *src, *args], cwd=folder, stdout=out, stderr=subprocess.STDOUT,
                               stdin=subprocess.DEVNULL, creationflags=subprocess.CREATE_NO_WINDOW, timeout=timeout)
    require(p.returncode==0, f'See {folder/log} (exit {p.returncode})')

def check(expected,actual):
    items={w['Handle']:w for w in actual}
    require(len(actual)==len(items)==len(expected['blocks']), 'Unexpected entity count')
    for key,ref in expected['blocks'].items():
        w=items[key]
        require(w['Kind']=='StaticBlock' and w['Name']==ref['name'] and w['Mirrored']==ref['mirrored'], str(w))
        require(w['Usable']!=ref['mirrored'] and not w['IsProxy'], str(w))
        if w['Mirrored']:
            require(w['Divisions'] is None, 'Mirrored partition accepted')
            continue
        require(w['ViewHint']==('plan' if expected['sheet']=='plan' else 'unknown'),
                'Unexpected geometric view hint '+key)
        for got,want in [(w['Width'],ref['width']), (w['X1']-expected['originX'],ref['left']),
                         (w['X2']-expected['originX'],ref['right']), (w['Y1'],ref['y']),
                         (w['Y2'],ref['y']), (w['Ratio'],ref['innerRatio'])]:
            require(same(got,want),f'{key} expected {want}, observed {got}')
        require(w['HasRatio'] and w['Divisions']==[w['Ratio']], 'Uncertain divisions')

def main():
    p=argparse.ArgumentParser(description=__doc__)
    p.add_argument('--acad-root',required=True,type=Path)
    seed=p.add_mutually_exclusive_group(required=True)
    seed.add_argument('--template',type=Path,help='Blank stock acadiso.dwt for standalone smoke test')
    seed.add_argument('--archive',type=Path,help='Optional controlled DWG archive with matching SHA-256 hashes')
    p.add_argument('--work',required=True,type=Path)
    p.add_argument('--native',action='append',type=Path,default=[])
    p.add_argument('--replay',action='append',type=Path,default=[],
                   help='Optional T30 lab snapshot_02/03/22 JSON beside the corresponding DWG for geometric replay only')
    p.add_argument('--sample',action='append',type=Path,default=[],help='Additional trusted local CAD file for observation only')
    args=p.parse_args()
    require(os.name=='nt','Windows only')
    acad=args.acad_root.resolve(strict=True)
    root=args.work.resolve()
    require(not str(root).startswith('\\\\'), 'Select a local test root')
    folder=root/('ev_'+uuid.uuid4().hex[:12]);folder.mkdir(parents=True)
    print('Independent test folder',folder,flush=True)
    fx=Path(os.environ['WINDIR'])/'Microsoft.NET/Framework64/v4.0.30319'
    source=PROJECT/'src/WindowEvidence.cs'
    tests=PROJECT/'tests/WindowEvidenceTests.cs'
    flags=['/nologo','/codepage:65001','/utf8output','/optimize+','/platform:x64','/target:library',
           '/reference:System.Runtime.Serialization.dll','/reference:System.Xml.Linq.dll','/out:EvidenceCheck.dll']
    flags.extend('/reference:'+str(acad/x) for x in ['acdbmgd.dll','accoremgd.dll','acmgd.dll'])
    run(folder,fx/'csc.exe',flags,[str(source),str(tests)],'compile.log')
    frames={}
    mapping={}
    expected={}
    if args.template:
        path=args.template.resolve(strict=True)
        require(path.name.lower()=='acadiso.dwt' and path.is_file(),'Use the trusted stock metric template')
        expected[path]=sha(path)
        shutil.copyfile(path,folder/'fixture.dwg')
    else:
        frames=json.loads(OBSERVATIONS.read_text(encoding='utf8'))['snapshots']
        with zipfile.ZipFile(args.archive) as z:
            for i,(name,row) in enumerate(frames.items()):
                require(re.fullmatch('[a-z_]+',name) and i<999, 'Check expected case names')
                file='dwg/'+name+'.dwg'
                require(z.getinfo(file).file_size<1_000_000, 'Unexpected fixture size')
                dst=folder/f'e{i:03d}.dwg'
                dst.write_bytes(z.read(file))
                require(sha(dst)==row['sha256'],'Unexpected '+name+' DWG')
                mapping[dst]=name
                if name=='plan':
                    shutil.copyfile(dst,folder/'fixture.dwg')
    for i,item in enumerate(args.native+args.sample,len(mapping)):
        path=item.resolve(strict=True)
        require(i<1000 and path.suffix.lower()=='.dwg' and path.is_file(),'Expected a local proxy test DWG')
        expected[path]=sha(path)
        dst=folder/f'e{i:03d}.dwg'
        shutil.copyfile(path,dst)
        require(sha(dst)==expected[path],'Input copy mismatch')
        mapping[dst]=None if i<len(frames)+len(args.native) else ''
    replays=[]
    for i,item in enumerate(args.replay):
        path=item.resolve(strict=True)
        require(i<1000 and path.suffix.lower()=='.json' and path.stat().st_size<1_000_000,'Unexpected replay file')
        dwg=path.with_suffix('.dwg')
        expected[path]=sha(path)
        expected[dwg]=sha(dwg)
        raw=json.loads(path.read_text(encoding='utf-8-sig'))
        items=[v for v in raw['items'] if v.get('type') in {'TDbOpening','TDbWall'}]
        require(raw['kept_sha256']==expected[dwg] and len(items)==11,'T30 capture and DWG mismatch')
        (folder/f'r{i:03d}.json').write_text(json.dumps(items,allow_nan=False),encoding='ascii')
        replays.append(dict(capture=expected[path],dwg=expected[dwg]))
    expected.update({f:sha(f) for f in folder.glob('*.dwg')})
    (folder/'fixture.marker').write_bytes(b'window-evidence-test/1')
    script=folder/'run.scr'
    script.write_bytes(('\r\n'.join([
        '(command "_.NETLOAD" (strcat (getvar "DWGPREFIX") "EvidenceCheck.dll"))',
        'PLOTNIBEVIDENCECHECK','_.QUIT','_Yes',''])).encode('ascii'))
    try:
        run(folder,acad/'accoreconsole.exe',['/i',str(folder/'fixture.dwg')],['/s',str(script),'/l','en-US'],'console.log')
    finally:
        for f,h in expected.items():
            require(sha(f)==h,'Input modified '+f.name)
    if (folder/'failure.json').exists():
        raise RuntimeError(json.loads((folder/'failure.json').read_bytes()))
    require((folder/'passed.json').exists(),'Test command did not finish. Inspect console.log')
    report={'controlsAndChecks':json.loads((folder/'passed.json').read_bytes()),'static':{},'native':[],'samples':[],
            'source':sha(source),'tests':sha(tests),'geometryReplays':replays}
    if frames:
        check(frames['plan'], json.loads((folder/'active.json').read_bytes()))
    for f,key in mapping.items():
        items=json.loads(f.with_suffix('.json').read_bytes())
        if key is None:
            proxies=sum(w['IsProxy'] for w in items)
            require(proxies>0 and all(not w['Usable'] for w in items if w['IsProxy']), 'Proxy safety test needs at least one proxy')
            report['native'].append(dict(file=f.name,sha=expected[f],proxies=proxies,rows=len(items)))
        elif not key:
            report['samples'].append(dict(file=f.name,sha=expected[f],rows=len(items),
                readable=sum(w['Usable'] for w in items), loose=sum(w['Kind']=='LineGroup' for w in items)))
        else:
            check(frames[key],items)
            report['static'][key]=dict(file=f.name,rows=len(items),usable=sum(w['Usable'] for w in items))
    (folder/'report.json').write_text(json.dumps(report,indent=2),encoding='utf8')
    print('PASS',report['controlsAndChecks'],'checks,',len(frames),'DWG snapshots,',
          sum(s['proxies'] for s in report['native']),'read-only proxies,',len(replays),'native geometry replays')
if __name__=='__main__':
    main()
