"""Optional, isolated Windows AutoCAD 2024 DWGSETVIEW regression.

Example from the plug-in directory (a trusted, empty acadiso.dwt is required):
    python -I -B tests/setview_host.py --acad "C:/Program Files/Autodesk/AutoCAD 2024" --template "path/to/acadiso.dwt"
A test may use --demo path/to/generated/Office-... instead, only for disposable
DWGOFFICE output. A fresh child of --out or the temp folder holds every tested
drawing, temporary DLL and log. No installation, saved drawing edits or security
changes are needed to run it on the original template or demo.
"""
import argparse
import hashlib
import json
import os
from pathlib import Path
import re
import shutil
import subprocess
import sys
import tempfile

HERE = Path(__file__).resolve().parent
SHEETS = ('front.dwg', 'plan.dwg', 'roof.dwg', 'section.dwg', 'stair.dwg')
INDEX = '.plotnib/project/tasks/set-view-cache-v2.bin'
LOAD = '(command "_.NETLOAD" (strcat (getvar "DWGPREFIX") "SetViewProbe.dll"))'
LINE = '(command "_.LINE" "_non" "0,0" "_non" "100,50" "")'
MARK = '(princ "\\nSET_CHECK_EXIT")(princ)'


def require(ok, message):
    if not ok:
        raise RuntimeError(message)


def sha(data):
    return hashlib.sha256(data).hexdigest()


def snapshot(folder):
    def signature(p):
        return sha(p.read_bytes()), p.stat().st_mtime_ns
    result = {p.name: signature(p) for p in folder.glob('*.dwg')}
    meta = folder/'.plotnib'
    if meta.exists():
        for root, subdirs, files in os.walk(meta):
            # Never walk a junction, even in an isolated test.
            subdirs[:] = [d for d in subdirs if not (Path(root)/d).stat(follow_symlinks=False).st_file_attributes & 1024]
            for name in files:
                path = Path(root)/name
                result[path.relative_to(folder).as_posix()] = signature(path)
    return result


def check_pair(folder, prefix, names):
    raw = prefix.with_suffix('.json').read_bytes()
    page = prefix.with_suffix('.html').read_bytes()
    marker = b'<script type="application/json" id="set-snapshot">'
    stamp = b'<meta name="set-sha256" content="'+sha(raw).encode()+b'">'
    require(page.count(marker) == page.count(stamp) == 1, "template markers and SHA")
    require(page.split(marker, 1)[1].split(b'</script>', 1)[0] == raw, "exact UTF-8 bytes")
    require(not any(c in raw for c in (b'<', b'>', b'&')), "escaped script content")
    doc = json.loads(raw)
    last = sorted((folder/'.plotnib/project/log').glob('*.json'))[-1]
    head = json.loads(last.read_bytes())
    project = last.stem.split('-', 1)[1]
    code = f"p{head['Number']:04d}"
    require(project == sha(last.read_bytes()) and set(doc) == {'format', 'project', 'code', 'drawings'}
            and doc['project'] == project and doc['code'] == code and doc['format'] == 'plotnib/set-view/1', "project pin")
    require(len(doc['drawings']) == len(names), "selected count")
    members = {m['Name']: m for m in head['Sheets']}
    result = {}
    for name, item in zip(names, doc['drawings']):
        row = item['drawing']
        require(set(item) == {'version', 'drawing'} and item['version'] == members[name]['Version']
                and row['format'] == 'dwg-context/1' and row['name'] == name
                and row['sha'] == members[name]['Sha'] == sha((folder/name).read_bytes()), "member pin "+name)
        require(row['rows'] and row['layers'] and not row['selected'] and 'incomplete' in row, "drawing context "+name)
        result[name] = row
    return result


def build(work, plugin, acad, minimal):
    fx = Path(os.environ['WINDIR'])/'Microsoft.NET/Framework64/v4.0.30319'
    dll = work/'SetViewProbe.dll'
    page = work/'viewer.html'
    if minimal:
        page.write_bytes(b'<!doctype html><meta charset="utf-8"><meta name="set-sha256" content="">'
                         b'<script type="application/json" id="set-snapshot">null</script>')
    else:
        subprocess.run([sys.executable, '-I', '-B', '-X', 'utf8', str(plugin/'web/set-view.py'), str(page)], check=True, cwd=work)
    refs = ['System.Drawing', 'System.Windows.Forms', 'System.Runtime.Serialization', 'System.Xml.Linq', 'System.Security']
    libs = [fx/'WPF'/f'{v}.dll' for v in ('WindowsBase', 'PresentationCore', 'PresentationFramework')]
    libs += [acad/f'{v}.dll' for v in ('acdbmgd', 'accoremgd', 'acmgd')]
    cmd = [str(fx/'csc.exe'), '/nologo', '/codepage:65001', '/utf8output', '/optimize+', '/platform:x64',
           '/target:library', '/out:'+str(dll), '/resource:'+str(page)+',PlotNib.SetView']
    cmd += ['/reference:'+v+'.dll' for v in refs]+['/reference:'+str(v) for v in libs]
    cmd += [str(p) for p in sorted((plugin/'src').glob('*.cs')) if p.name.lower() not in ('setview.cs','setviewcache.cs')]
    cmd += [str(HERE.parent/'src/SetView.cs'), str(HERE.parent/'src/SetViewCache.cs'), str(HERE/'SetViewChecks.cs')]
    subprocess.run(cmd, cwd=work, check=True)
    return dll


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument('--acad', required=True, type=Path, help='AutoCAD 2024 installation directory')
    sample = parser.add_mutually_exclusive_group(required=True)
    sample.add_argument('--template', type=Path)
    sample.add_argument('--demo', type=Path)
    parser.add_argument('--out', type=Path, help='existing scratch directory')
    parser.add_argument('--plugin-root', type=Path, default=HERE.parent)
    parser.add_argument('--minimal-template', action='store_true', help='exercise data and host without bundling the frontend')
    args = parser.parse_args()
    require(sys.platform == 'win32', 'AutoCAD Core Console for Windows is required')
    plugin = args.plugin_root.resolve(strict=True)
    sys.path.insert(0, str(plugin/'tests'))
    import host
    acad = args.acad.resolve(strict=True)
    exe = (acad/'accoreconsole.exe').resolve(strict=True)
    work = Path(tempfile.mkdtemp(prefix='sv-', dir=args.out)).resolve()
    print('Isolated test directory', work, flush=True)
    os.environ.update(TEMP=str(work), TMP=str(work))
    dll = build(work, plugin, acad, args.minimal_template)
    finished = []
    skipped = []
    measurements = {}

    def run(folder, phase, commands, *, expected=(), before_load='', read_only=False, additions=0,
            current='plan.dwg', can_index=False):
        if not (folder/dll.name).exists():
            shutil.copyfile(dll, folder/dll.name)
        before = snapshot(folder)
        log = host.run(exe, folder/current, phase, [*commands, MARK], loader=before_load+LOAD)
        done = re.search(r'(?m)^SET_CHECK_EXIT\s*$', log)
        if not done or not all(s in log for s in expected) or 'SET_VIEW_CHECK_FAILED' in log:
            raise RuntimeError(phase+' failed in '+str(folder)+'\n'+log[-1460:])
        if read_only:
            after = snapshot(folder)
            if can_index:
                before.pop(INDEX, None)
                after.pop(INDEX, None)
            added = set(after)-set(before)
            require(all(after.get(k) == v for k, v in before.items()), phase+' saved or changed project data')
            require(len(added) == additions and all(re.fullmatch(
                r'\.plotnib/project/tasks/set-view-p\d+-[0-9a-f]{16}\.(?:json|html)', k) for k in added),
                phase+' unexpected output '+str(added))
        finished.append(phase)
        print('PASS', phase, flush=True)
        return log

    def export(folder, phase, choice, names, hits, *, cached=False, allow_index=True):
        count = len(names)
        log = run(folder, phase, ['DWGSETVIEW', choice], expected=('PLOTNIB_SET_VIEW ', ' sheets='+str(count),),
                  read_only=True, additions=0 if cached else 2, can_index=allow_index)
        found = re.findall(r'PLOTNIB_SET_VIEW_(?:JSON|HTML) (.+?)\.(?:json|html)\s*$', log, flags=re.M)
        require(len(found) == 2 and found[0] == found[1], 'console paths')
        prefix = Path(found[0])
        require(prefix.parent == folder/'.plotnib/project/tasks', 'published outside tasks')
        sheets = check_pair(folder, prefix, names)
        def metrics(tag):
            line = next(s for s in log.splitlines() if 'PLOTNIB_SET_'+tag+' ' in s)
            return dict(re.findall(r'(\w+)=([\d./]+)',line))
        stats = metrics('CACHE')
        require(stats['hits'] == f'{hits}/{count}' and int(stats['parsed']) == count-hits, phase+' '+str(stats))
        require(int(stats['indexBytes']) <= 128*1024 and int(stats['readBytes'])<=90*1024*1024, 'cache limits')
        require((int(stats['outputWritten']) == 0) == cached, 'unexpected file writes')
        if not allow_index:
            require(int(stats['indexWritten'])==0,'warm reads should not rewrite the index')
        files = re.findall(r'PLOTNIB_SET_SOURCE n=(\d+) version=(\d+) sha=([0-9a-f]{64}) status=(\w+) bytes=(\d+) ms=([\d.]+)', log)
        require(len(files) == count and len([r for r in files if r[3]=='hit']) == hits,'by-sheet metric')
        per_sheet = []
        for name, row in zip(names, files):
            require(sheets[name]['sha'] == row[2] and row[3] in {'hit','miss'}, 'bad digest or status')
            per_sheet.append(dict(name=name, version=int(row[1]), sha=row[2], status=row[3], size=int(row[4]), ms=float(row[5])))
        require('PLOTNIB_SET_CACHE_NOTE ' not in log and 'status=ineligible' not in log, 'cache miss reasons exposed')
        measurements[phase] = dict(stats=stats, timing=metrics('TIMING'), sheets=per_sheet)
        print('CACHE',phase,stats['hits'],'parsed',stats['parsed'],'ms',metrics('TIMING')['totalMs'], flush=True)
        return sheets

    def rejected(folder, phase, choice, why, **kwargs):
        log = run(folder, phase, ['DWGSETVIEW', choice], read_only=True, **kwargs)
        require('PLOTNIB_SET_VIEW ' not in log and any(token in log for token in why), phase+' rejection unclear\n'+log[-950:])

    base = work/'main'
    base.mkdir()
    if args.demo:
        sources = {name: args.demo/name for name in SHEETS}
    else:
        require(args.template.name.lower() == 'acadiso.dwt', 'Use the blank metric template')
        seed = work/'seed'
        seed.mkdir()
        shutil.copyfile(args.template, seed/'plan.dwg')
        run(seed, 'seed', [LINE, '_.QSAVE'])
        sources = {name: seed/'plan.dwg' for name in SHEETS}
    original = {k: sha(p.read_bytes()) for k,p in sources.items()}
    for name in SHEETS:
        shutil.copyfile(sources[name], base/name)
    (base/'only-synthetic-setview').write_bytes(b'test')
    run(base, 'init', ['DWGPINIT', 'ALL', 'CREATE', 'DWGCONTEXT', 'DWGWTNEW', '1', 'AI'],
        expected=('PLOTNIB_PROJECT p0001 sheets=5', 'PLOTNIB_CONTEXT ', 'PLOTNIB_TREE p0001'))
    tree = base/'PlotNib副本'/'AI'
    records = list((base/'.plotnib').glob('*/tasks/task-*.json'))
    require(len(records) == 1, 'standalone context missing')
    context = json.loads(records[0].read_bytes())
    full = export(base, 'all', 'ALL', SHEETS, 0)
    require(full['plan.dwg'] == context, 'DWGSETVIEW projection differs from DWGCONTEXT')
    export(base, 'cached', 'ALL', SHEETS, 5, cached=True, allow_index=False)
    two = export(base, 'two', 'ROOF.dwg|Plan.DWG', ('roof.dwg','plan.dwg'), 2)
    export(base, 'five-again', 'ALL', SHEETS, 5, cached=True, allow_index=False)
    require(all(v == full[k] for k,v in two.items()), 'selection alias changed context')
    run(base, 'guards', ['DWGTESTSETVIEW'], expected=('PLOTNIB_SET_VIEW_CHECKS ',), read_only=True)
    (tree/'only-synthetic-setview').write_bytes(b'test')
    export(tree, 'branch', 'plan.dwg', ('plan.dwg',),0)
    export(tree, 'branch-full', 'ALL', SHEETS,1)
    run(tree, 'change', [LINE, 'DWGCOMMIT', 'local line'], expected=('PLOTNIB_COMMIT 2',))
    rejected(tree, 'uncommitted', 'stair.dwg', ('检查时版本已变化', '核验未通过'))
    run(tree, 'commit', ['DWGPCOMMIT', 'one sheet'], expected=('PLOTNIB_PROJECT p0002 sheets=5 changed=1',))
    changed = export(tree, 'revised', 'ALL', SHEETS,4)
    require(len(changed['plan.dwg']['rows']) == len(full['plan.dwg']['rows'])+1, 'v2 not loaded')
    require(all(changed[k] == full[k] for k in SHEETS if k != 'plan.dwg'), 'untouched sheet changed')
    run(tree, 'restore', ['DWGTESTSETRESTORE'], expected=('PLOTNIB_TEST_RESTORED p0003',), current='front.dwg')
    rolled = export(tree, 'rolled', 'ALL', SHEETS, 5)
    require(rolled == full and measurements['rolled']['sheets'][1]['version'] == 3, 'old version leaked on restore')
    cachefile = base/INDEX
    cachefile.rename(base/'held-index.bin')
    export(base, 'cleared', 'ALL', SHEETS, 0, cached=True)
    cachefile.write_bytes(b'broken local fixture')
    export(base, 'bad-index', 'ALL', SHEETS, 0, cached=True)
    export(base, 'rebuilt', 'ALL', SHEETS, 5, cached=True, allow_index=False)
    before = max(cachefile.parent.glob('set-view-*.json'), key=lambda p:p.stat().st_size)
    changed_source = before.read_bytes().replace(b'plan.dwg',b'fake.dwg')
    before.write_bytes(changed_source)
    export(base, 'bad-source', 'ALL', SHEETS, 0)
    require(before.read_bytes()==changed_source, 'a changed source must be left intact')
    export(base, 'fallback', 'ALL', SHEETS, 5, cached=True, allow_index=False)
    rejected(base, 'duplicate', 'PLAN.dwg|plan.dwg', ('1 至 8',))
    rejected(base, 'unknown', 'other.dwg', ('不在这套项目',))
    rejected(base, 'dirty', 'front.dwg', ('未保存',), before_load=LINE+'\r\n')

    def clone(label):
        dest = work/label
        dest.mkdir()
        for member in SHEETS:
            shutil.copyfile(base/member,dest/member)
        shutil.copytree(base/'.plotnib', dest/'.plotnib', ignore=shutil.ignore_patterns('tasks'))
        return dest

    broken = clone('broken')
    blob = next((broken/'.plotnib/objects').rglob('*.bin'))
    blob.write_bytes(b'corrupt fixture')
    rejected(broken, 'damaged', 'plan.dwg', ('核验未通过',))
    stale = clone('stale')
    with (stale/'front.dwg').open('ab') as f:
        f.write(b'changed after commit')
    rejected(stale, 'external', 'plan.dwg', ('核验未通过', '磁盘', '当前文件', '已变化', '版本'))
    stopped = clone('paused')
    marker = next((stopped/'.plotnib').glob('*/record'))
    marker.rename(marker.with_suffix('.disabled'))
    rejected(stopped, 'disabled', 'front.dwg', ('启用历史', '已暂停', '核验未通过', '已停止'))
    blocked = clone('occupied')
    (blocked/'.plotnib/project/tasks').write_bytes(b'test')
    rejected(blocked, 'blocked', 'plan.dwg', ('同名文件',))
    disabled_cache = clone('unavailable')
    (disabled_cache/INDEX).mkdir(parents=True)
    export(disabled_cache, 'unavailable', 'ALL', SHEETS, 0, allow_index=False)
    dims = work/'dims'
    dims.mkdir()
    (dims/'only-synthetic-setview').write_bytes(b'test')
    shutil.copyfile(sources['plan.dwg'],dims/'plan.dwg')
    run(dims,'dimensions',['DWGTESTSETDIMS'],expected=('PLOTNIB_TEST_DIMS',))
    members = ('AC1027.dwg','AC1032.dwg')
    for name in members:
        require((dims/name).read_bytes().startswith(name[:6].encode()), 'wrong DWG fixture format')
    run(dims,'dims-init',['DWGPINIT','ALL','CREATE'],expected=('PLOTNIB_PROJECT p0001 sheets=3',))
    fresh = export(dims,'dims-cold','|'.join(members),members,0)
    for name,block in zip(members,('format','structure')):
        ctx = fresh[name]
        require(ctx.get('trialBlock')==block, 'trial policy '+name)
        rows = {r['type']:r for r in ctx['rows']}
        require(rows['DIMENSION']['measure']==80 and rows['DIMENSION']['parts'], 'dimension projection')
        require('placement' not in rows['INSERT'] and rows['INSERT']['parts'], 'view-only reference')
    require(export(dims,'dims-warm','|'.join(members),members,2,cached=True,allow_index=False)==fresh,
            'cached projection or trial eligibility changed')
    require(export(dims,'dims-subset',members[0],members[:1],1)[members[0]]==fresh[members[0]],
            'partial projection lost legacy policy')
    linked = clone('linked')
    import _winapi
    elsewhere = work/'must-remain-empty'
    elsewhere.mkdir()
    task_link = linked/'.plotnib/project/tasks'
    try:
        task_link.symlink_to(elsewhere, target_is_directory=True)
    except OSError:
        try:
            _winapi.CreateJunction(str(elsewhere), str(task_link))
        except OSError as e:
            skipped.append('junction: '+str(e))
            print('SKIP', skipped[-1], flush=True)
    if task_link.exists() and task_link.stat(follow_symlinks=False).st_file_attributes & 1024:
        rejected(linked, 'link', 'plan.dwg', ('链接',))
    else:
        require(bool(skipped), 'did not create a junction')
    require(not list(elsewhere.iterdir()), 'junction was followed')
    referenced = work/'xref'
    referenced.mkdir()
    (referenced/'only-synthetic-setview').write_bytes(b'test')
    for name in ('plan.dwg', 'front.dwg'):
        shutil.copyfile(sources[name], referenced/name)
    run(referenced, 'attach', ['DWGTESTSETXREF', '_.QSAVE'], expected=('PLOTNIB_TEST_XREF',))
    run(referenced, 'xref-init', ['DWGPINIT', 'ALL', 'CREATE'], expected=('PLOTNIB_PROJECT p0001',))
    rejected(referenced, 'xref-reject', 'front.dwg|plan.dwg', ('外部参照',))
    require(original == {k: sha(p.read_bytes()) for k,p in sources.items()}, 'fixture changed')
    summary = dict(phases=finished, skipped=skipped, rowCounts={k:len(v['rows']) for k,v in full.items()},
                   outputs=[p.name for p in sorted((base/'.plotnib/project/tasks').glob('set-view-*'))])
    (work/'cache-metrics.json').write_text(json.dumps(measurements, ensure_ascii=False, indent=2)+'\n', encoding='utf8')
    (work/'result.json').write_text(json.dumps(summary, ensure_ascii=False, indent=2)+'\n', encoding='utf8')
    print('SET_VIEW_OK', json.dumps(summary, ensure_ascii=False))


if __name__ == '__main__':
    main()
