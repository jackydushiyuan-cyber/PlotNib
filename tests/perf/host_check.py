"""AutoCAD 2024 Core Console. Use only a trusted blank metric acadiso.dwt.
Makes a new local fixture, compares 33 saved DWGs with their history exports
and reopens the first, middle and last export. Does not use an installed add-in.
"""
import argparse
import json
import os
from pathlib import Path
import re
import shutil
from statistics import median
import subprocess
import sys
import tempfile

HERE = Path(__file__).resolve().parent
sys.path.insert(0, str(HERE.parent))
import host

SOURCES = ('History', 'Changes', 'Journal', 'Ledger', 'Project', 'ProjectRestore',
           'Worktrees', 'ObjectLinks', 'InheritedLinks')
LOAD = '(command "_.NETLOAD" (strcat (getvar "DWGPREFIX") "CadHistory.dll"))'


def build(root, cad):
    compiler = Path(os.environ['WINDIR'])/'Microsoft.NET/Framework64/v4.0.30319/csc.exe'
    sources = [str(HERE.parent.parent/'src'/(name+'.cs')) for name in SOURCES]
    args = [str(compiler), '/nologo', '/codepage:65001', '/utf8output', '/optimize+', '/platform:x64',
            '/reference:System.Runtime.Serialization.dll', '/reference:System.Xml.Linq.dll']
    libs = ['/reference:'+str(cad/(name+'.dll')) for name in ('acdbmgd', 'accoremgd', 'acmgd')]
    subprocess.run([*args, *libs, '/target:library', '/out:'+str(root/'cad/CadHistory.dll'),
                    *sources, str(HERE/'CadHistory.cs')], cwd=root, check=True)
    runner = root/'HistoryWorkload.exe'
    subprocess.run([*args, '/target:exe', '/out:'+str(runner), *sources, str(HERE/'HistoryWorkload.cs')],
                   cwd=root, check=True)
    return runner


def verify_exports(folder, revisions):
    host.check(len(list(folder.glob('v*.dwg'))) == 33, 'Expected 33 new exports')
    for revision in revisions:
        path = folder/f"v{revision['version']:04d}.dwg"
        host.check(path.stat().st_size == revision['bytes'] and host.digest(path) == revision['sha256'],
                   'History export mismatch '+path.name)


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument('--acad', required=True, type=Path)
    parser.add_argument('--template', required=True, type=Path)
    parser.add_argument('--out', type=Path, default=Path(tempfile.gettempdir()))
    args = parser.parse_args()
    cad = args.acad.resolve(strict=True)
    exe = (cad/'accoreconsole.exe').resolve(strict=True)
    source = args.template.resolve(strict=True)
    parent = args.out.resolve(strict=True)
    host.check(sys.platform == 'win32' and source.name.lower() == 'acadiso.dwt', 'Blank Windows metric template required')
    host.check(parent.is_dir() and not str(parent).startswith('\\\\') and len(str(parent)) < 76, 'Use a short local --out folder')
    start = host.digest(source)
    root = Path(tempfile.mkdtemp(dir=parent, prefix='perf-check-'))
    print('New dataset', root, flush=True)
    folder = root/'cad'
    folder.mkdir()
    (folder/'perf-only').write_text('isolated fixture', encoding='ascii')
    dwg = folder/'bench.dwg'
    shutil.copyfile(source, dwg)
    os.environ.update(TMP=str(root), TEMP=str(root))
    runner = build(root, cad)
    commands = ['DWGTESTPERFFILL', '_.QSAVE', 'DWGTESTPERFSNAP']
    for i in range(32):
        commands += [f'(command "_.CIRCLE" "_non" "{i*500+200},100" "10")', '_.QSAVE', 'DWGTESTPERFSNAP']
    log = host.run(exe, dwg, 'generate', commands, LOAD)
    records = [dict(version=int(n), bytes=int(size), sha256=digest)
               for n, size, digest in re.findall(r'(?m)^PERF_REV (\d+) (\d+) ([0-9a-f]{64})\s*$', log)]
    host.check([r['version'] for r in records] == list(range(1, 34)) and
               len({r['sha256'] for r in records}) == 33, 'Incomplete or identical saves')
    host.check(host.digest(dwg) == records[-1]['sha256'], 'Last working drawing differs')
    report = root/'measurements.txt'
    with report.open('xb') as output:
        subprocess.run([str(runner), 'cad'], cwd=root, check=True, stdout=output, timeout=240)
    lines = report.read_text(encoding='ascii').splitlines()
    timings = [dict(re.findall(r'([a-zA-Z0-9]+)=([0-9.]+)', line)) for line in lines if line.startswith('CHECK cad ')]
    host.check(len(timings) == 6, 'Expected one warmup and five trials')
    last = timings[-1]
    byte_count = sum(r['bytes'] for r in records)
    block_count = sum((r['bytes']+262143)//262144 for r in records)
    host.check(byte_count == int(last['readBytes'])+int(last['reusedBytes']) == int(last['rawBytes']) and
               block_count == int(last['reads'])+int(last['reused']), 'Incorrect audit counters')
    export = root/'verify-export'
    verify_exports(export, records)
    reopened = []
    for n in (1, 17, 33):
        path = export/f'v{n:04d}.dwg'
        commands = [
            '(setq s (ssget "_X" (list (cons 0 "LINE"))))',
            '(setq c (ssget "_X" (list (cons 0 "CIRCLE"))))',
            '(princ (strcat "\\nPERF_LINES " (itoa (sslength s)) " CIRCLES " '
            '(itoa (if c (sslength c) 0)) " DBMOD " (itoa (getvar "DBMOD")) "\\n"))(princ)'
        ]
        log = host.run(exe, path, f'read-{n}', commands, '(princ "PERF_VERIFY")(princ)')
        expected = f"PERF_LINES 40000 CIRCLES {n-1} DBMOD 0"
        host.check(expected in log, 'Reopen mismatch '+path.name)
        reopened.append(dict(version=n, lines=40000, circles=n-1, dbmod=0))
    verify_exports(export, records)
    host.check(host.digest(source) == start and host.digest(dwg) == records[-1]['sha256'], 'Source changed')
    ms = median(float(t['ms']) for t in timings[1:])
    receipt = dict(status='passed', templateSha256=start, versions=records, reopened=reopened,
                   samples=timings, warmMedianMs=ms, referenceBytes=byte_count, referenceBlocks=block_count)
    (root/'receipt.json').write_text(json.dumps(receipt, indent=2), encoding='utf-8')
    print(f"PASS 33 QSAVE exports and three reopens. Warm median {ms:.2f} ms, "
          f"{last['reads']} reads, {last['reused']} reuses.")


if __name__ == '__main__':
    main()
