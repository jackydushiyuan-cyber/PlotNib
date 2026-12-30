"""Replay external redraws in a new, private folder. Use two trusted, fully changed sets."""
from pathlib import Path
import argparse
import json
import re
import shutil
import sys
import tempfile
import time

sys.path.insert(0, str(Path(__file__).resolve().parent))
import host
from projects import sets


def main():
    ap = argparse.ArgumentParser(description=__doc__)
    for name in ('acad', 'before', 'after', 'out'):
        ap.add_argument('--' + name, type=Path, required=True)
    opt = ap.parse_args()
    root = Path(tempfile.mkdtemp(dir=opt.out, prefix='ext-'))
    print(root, flush=True)
    host.check_bundle(root)
    def signature(folder):
        return {p.name: host.digest(p) for p in sorted(folder.glob('*.dwg'))}
    first, second = signature(opt.before), signature(opt.after)
    n = len(first)
    host.check(2 <= n <= 8 and first.keys() == second.keys()
               and all(first[k] != second[k] for k in first), 'Expected two matching, fully redrawn sets')
    names = list(first)
    for name in names:
        shutil.copyfile(opt.before / name, root / name)
    view = ['DWGSETVIEW', 'ALL']
    loader = '(command "_.NETLOAD" (strcat (getvar "DWGPREFIX") "PlotNib.dll"))'
    def run(phase, commands, *expected):
        saved = signature(root)
        t = time.monotonic()
        log = host.run(opt.acad / 'accoreconsole.exe', root / names[0], phase,
                       commands + ['(princ "\\nEXTERNAL_DONE")(princ)'], loader)
        print(phase, round(time.monotonic() - t, 3), *[line for line in log.splitlines()
              if 'PLOTNIB_SET_TIMING' in line or 'PLOTNIB_SET_CACHE ' in line], flush=True)
        for marker in (*expected, 'EXTERNAL_DONE'):
            host.check(marker in log, f'{phase} missing {marker}')
        host.check(saved == signature(root), 'Command wrote to DWG')
        return log

    run('baseline', ['DWGPINIT','ALL','CREATE'] + view, f'PLOTNIB_PROJECT p0001 sheets={n}')
    host.check(len(sets(root)) == 1, 'Baseline missing')
    for name in names:
        shutil.copyfile(opt.after / name, root / name)
    status = run('cancel', ['DWGPSTATUS','DWGPCOMMIT','CANCEL'],
                 f'changed={n} issues=0 external={n}', 'PLOTNIB_IMPORT_CANCELLED')
    token = re.search(r'PLOTNIB_IMPORT_REVIEW ([0-9a-f]{64})', status).group(1)
    run('stale', ['DWGPCOMMIT', 'IMPORT ' + '0'*64], 'PLOTNIB_IMPORT_CANCELLED')
    host.check(all(len(list((host.drawing_folder(root / name)/'log').glob('*.json'))) == 1
                   for name in names), 'Cancelled external changes were registered')
    run('import', ['DWGPCOMMIT','IMPORT '+token,'external redraw','DWGPVERIFY'] + view,
        f'PLOTNIB_PROJECT p0002 sheets={n} changed={n}', f'PLOTNIB_IMPORTED {n}',
        f'PLOTNIB_SET_VERIFY 2 sheets={n} issues=0')
    host.check(len(sets(root)) == 2 and all(len(host.chain(root / k))==2 for k in names),
               'Expected one added version per drawing')
    run('reopen', ['DWGPSTATUS'] + view, 'changed=0 issues=0 external=0', f'hits={n}/{n} parsed=0')
    # A new DWG binary with a different digest, produced in a separate directory.
    child = root / 'source'
    child.mkdir()
    roof = names[-1]
    original = child / roof
    shutil.copyfile(opt.after / roof, original)
    host.run(opt.acad / 'accoreconsole.exe', original, 'fresh',
             ['(command "_.LINE" "_non" "11,22" "_non" "33,44" "")', '_.QSAVE'], '(princ)')
    host.check(host.digest(original) != second[roof], 'No change to last drawing')
    shutil.copyfile(original, root / roof)
    run('partial', ['DWGPSTATUS','DWGPCOMMIT','IMPORT','one drawing','DWGPVERIFY'] + view,
        'changed=1 issues=0 external=1', 'PLOTNIB_IMPORTED 1',
        f'PLOTNIB_SET_VERIFY 3 sheets={n} issues=0', f'hits={n-1}/{n} parsed=1')
    host.check(len(sets(root))==3 and all(len(host.chain(root / k))==2 for k in names[:-1])
               and len(host.chain(root / roof))==3, 'Unexpected unchanged file revisions')
    run('warm', view, f'hits={n}/{n} parsed=0')
    def snapshots(code):
        raw, = (root/'.plotnib/project/tasks').glob('set-view-'+code+'-*.json')
        return json.loads(raw.read_bytes())['drawings']
    old, new = snapshots('p0002'), snapshots('p0003')
    host.check(old[:-1] == new[:-1] and old[-1] != new[-1], 'Wrong snapshot reuse')
    host.check(signature(opt.before)==first and signature(opt.after)==second, 'Source changed')
    print('PASS external cancel, stale review, one commit, native reopen and incremental view')


if __name__ == '__main__':
    main()
