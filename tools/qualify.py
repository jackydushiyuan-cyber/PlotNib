"""Local, opt-in Windows release qualification. No installation, upload or account access."""
from __future__ import annotations

import argparse
from datetime import datetime, timezone
from hashlib import sha256
import json
import os
from pathlib import Path
import re
import runpy
import shutil
import struct
import subprocess
import sys
import tempfile
import time
import zipfile

ROOT = Path(__file__).resolve().parents[1]
api = runpy.run_path(str(ROOT / 'release.py'))
VERSION = api['VERSION']
DLL = 'PlotNib.bundle/' + api['FILES'][1]
OWN = ('PlotNib.dll', 'PlotNib.exe', 'PlotNibAssistant.exe')
LAST_RELEASE = 'ac40f6967f9120e4f2141bb6acb7b1efda01bcb4e924fdc64f374f209ccecae4'
require = api['require']
digest = api['digest']
PY = [sys.executable, '-I', '-B', '-X', 'utf8']
PS = ['pwsh.exe', '-NoProfile', '-NonInteractive', '-File']


def stamp():
    return datetime.now(timezone.utc).isoformat(timespec='seconds')


def file_sha(path):
    with path.open('rb') as stream:
        return sha256(stream.read()).hexdigest()


def plain_inputs(folder, names):
    require({p.name for p in folder.iterdir()} == set(names), 'Unexpected files in return folder')
    for name in names:
        path = folder / name
        require(path.resolve(strict=True) == path and path.is_file() and path.stat().st_size <= 32 << 20,
                'Expected a regular, local signing result')
    return {k: (folder / k).read_bytes() for k in names}


def compare_pe(original, signed):
    """Permit only Authenticode PE header updates and one appended certificate table."""
    require(original[:2] == b'MZ' and len(original) >= 256, 'Missing PE image')
    pe, = struct.unpack_from('<I', original, 60)
    opt = pe + 24
    require(pe >= 64 and original[pe:pe+4] == b'PE\0\0' and opt + 152 <= len(original),
            'Invalid PE header')
    magic, = struct.unpack_from('<H', original, opt)
    require(magic in (0x10b, 0x20b), 'Invalid optional header')
    table = opt + (112 if magic == 0x20b else 96) + 32
    require(original[table:table+8] == bytes(8) and len(signed) > len(original), 'Expected unsigned input')
    start, length = struct.unpack_from('<II', signed, table)
    require(start == (len(original) + 7) // 8 * 8 and length >= 8 and length % 8 == 0
            and start + length == len(signed) and not any(signed[len(original):start]),
            'Invalid certificate range')
    size, revision, kind = struct.unpack_from('<IHH', signed, start)
    require(8 < size <= length and length-size < 8 and revision == 0x200 and kind == 2
            and not any(signed[start+size:]), 'Expected one PKCS#7 signature')
    checksum = opt + 64
    for left, right in ((0, checksum), (checksum+4, table), (table+8, len(original))):
        require(original[left:right] == signed[left:right], 'Signed executable content changed')


def update_bundle(package, dll):
    files = api['FILES']
    result = dict(package)
    result[DLL] = dll
    contents = {k: result['PlotNib.bundle/' + k] for k in files}
    lines = [digest(contents[k]).upper() + '  ' + k.replace('/', '\\') for k in files]
    result['bundle.sha256'] = ('\r\n'.join(lines) + '\r\n').encode('ascii')
    api['signed_list'](result['bundle.sha256'], set(files), contents, 'signed bundle')
    return result


def materialize(root, inputs):
    """Write only enumerated names from the audited source or release manifest."""
    root.mkdir()
    for name, value in inputs.items():
        path = root / name
        require(path.is_relative_to(root) and '..' not in path.parts, 'Unexpected output path')
        path.parent.mkdir(parents=True, exist_ok=True)
        with path.open('xb') as f:
            f.write(value)


def from_zip(path, expected):
    with zipfile.ZipFile(path) as f:
        require(sorted(f.namelist()) == sorted('PlotNib/' + key for key in expected),
                'Unexpected or duplicate archive entry')
        data = {key: f.read('PlotNib/' + key) for key in expected}
    require(data == expected, 'Package differs from tested inputs')
    return data


def request(path, originals):
    with zipfile.ZipFile(path, 'x', zipfile.ZIP_DEFLATED) as z:
        for name in OWN:
            z.writestr(name, originals[name])
    return file_sha(path)


def resume(path, expected_sha):
    require(file_sha(path) == expected_sha, 'Signing request digest mismatch')
    with zipfile.ZipFile(path) as z:
        require(sorted(z.namelist()) == sorted(OWN) and all(x.file_size < 32 << 20 for x in z.infolist()),
                'Unexpected signing input')
        return {name: z.read(name) for name in OWN}


def previous_bundle(path, scratch):
    require(file_sha(path) == LAST_RELEASE, 'Expected the official PlotNib 0.14.0 AutoCAD package')
    names = ('PackageContents.xml', 'Contents/v0.14.0/PlotNib.dll', 'Contents/v0.14.0/collaborate.html')
    with zipfile.ZipFile(path) as z:
        old = {k: z.read('PlotNib/PlotNib.bundle/' + k) for k in names}
        api['signed_list'](z.read('PlotNib/bundle.sha256'), set(names), old, 'previous bundle')
    materialize(scratch / 'previous', old)
    return old


def parse_evidence(log, markers, minimum):
    require(all(marker in log for marker in markers), 'Missing required result marker')
    hosts = re.findall(r'^VERIFIED_HOST \d+ (removed|clean|absent)$', log, re.M)
    require(len(hosts) >= minimum, 'Missing runtime module verification')
    return {'module_checks': len(hosts), 'recovered_redirects': hosts.count('removed')}


def choose_sdk(exe):
    if exe:
        return exe.resolve(strict=True)
    base = Path(os.environ.get('ProgramFiles(x86)', '')) / 'Windows Kits/10/bin'
    choices = sorted(base.glob('10.*/x64/signtool.exe'), reverse=True)
    require(choices, 'Provide --signtool from the Windows SDK')
    return choices[0]


def validate_args(args):
    require(os.name == 'nt', 'Windows x64 and AutoCAD 2024 required')
    args.acad_root = args.acad_root.resolve(strict=True)
    args.template = args.template.resolve(strict=True)
    require(args.template.name.lower() == 'acadiso.dwt' and args.template.is_file(), 'Use stock acadiso.dwt')
    for filename in ('accoreconsole.exe', 'acad.exe', 'acdbmgd.dll'):
        require((args.acad_root / filename).is_file(), 'AutoCAD root is incomplete')
    args.signtool = choose_sdk(args.signtool)
    require(args.signtool.name.casefold() == 'signtool.exe', 'Select Windows SDK SignTool')
    require(file_sha(args.python_embed) == api['EMBEDDABLE_SHA'], 'Unexpected CPython ZIP')
    signed = [args.signed_dir, args.baseline, args.signer_sha256, args.request_sha256]
    require(not any(signed) or all(signed), 'Signed return needs baseline, request digest, return folder and signer pin')
    if args.signed_dir:
        require(all(re.fullmatch('[A-Fa-f0-9]{64}', p) for p in signed[2:]), 'Invalid SHA-256 pin')
        args.signed_dir = args.signed_dir.resolve(strict=True)
        args.baseline = args.baseline.resolve(strict=True)
        require(args.baseline.parent == ROOT / 'build', 'Select the earlier local run directory')


def check_baseline(path, source, dll, expected):
    report = json.loads((path / 'report.json').read_bytes())
    require(report['status'] == 'passed' and report['channel'] == 'unsigned-preview'
            and report['version'] == VERSION and report['request_sha256'] == expected
            and report['source_sha256'] == source, 'Wrong or incomplete baseline')
    original = resume(path / 'to-sign.zip', expected)
    require(original[OWN[0]] == dll and report['binaries'] == {k:digest(v) for k,v in original.items()},
            'Unsigned build changed')
    return original


class Qualification:
    def __init__(self, args):
        self.args = args
        build = ROOT / 'build'
        build.mkdir(exist_ok=True)
        api['plain'](build)
        self.out = Path(tempfile.mkdtemp(prefix='qual-', dir=build))
        self.logs = self.out / 'private'
        self.logs.mkdir()
        self.report = dict(schema='plotnib/qualification/1', version=VERSION, status='running',
                           channel='signed-candidate' if args.signed_dir else 'unsigned-preview',
                           started=stamp(), desktop='not-tested', tianzheng='not-tested',
                           third_party_machine='not-tested', checks=[])
        self.clock = time.monotonic()
        print('Qualification:', self.out, flush=True)

    def save(self):
        self.report['seconds'] = round(time.monotonic() - self.clock, 2)
        tmp = self.out / 'report.tmp'
        tmp.write_text(json.dumps(self.report, ensure_ascii=False, indent=2) + '\n', encoding='utf8')
        tmp.replace(self.out / 'report.json')

    def step(self, label, argv, markers=(), minimum=0, env=None):
        item = dict(name=label, status='running')
        self.report['checks'].append(item)
        self.save()
        print('Running', label, flush=True)
        started = time.monotonic()
        log = self.logs / (label + '.log')
        try:
            with log.open('xb') as output:
                done = subprocess.run(argv, cwd=ROOT, env=env, stdin=subprocess.DEVNULL,
                                      stdout=output, stderr=subprocess.STDOUT, timeout=1800)
            require(done.returncode == 0, f'{label} exited {done.returncode}. See {log}')
            text = log.read_text('utf8', errors='replace')
            item.update(parse_evidence(text, markers, minimum))
            item['status'] = 'passed'
            return text
        finally:
            item['ms'] = round((time.monotonic() - started) * 1000)
            if item['status'] != 'passed':
                item['status'] = 'failed'
            self.save()

    def binaries(self, source, package):
        a = self.args
        root = self.logs / 'modules'
        if not a.signed_dir:
            old = {OWN[0]: package[DLL], **api['build_launchers'](self.logs, source)}
            values = old
            self.report['request_sha256'] = request(self.logs / 'to-sign.zip', values)
        else:
            old = check_baseline(a.baseline, self.report['source_sha256'], package[DLL], a.request_sha256.lower())
            values = plain_inputs(a.signed_dir, OWN)
            for key in OWN:
                compare_pe(old[key], values[key])
            self.report['request_sha256'] = a.request_sha256.lower()
            self.report['signer_certificate_sha256'] = a.signer_sha256.lower()
            for key in OWN[1:]:
                (self.logs / key).write_bytes(values[key])
            package = update_bundle(package, values[OWN[0]])
        materialize(root, values)
        self.step('authenticode', [*PS, ROOT/'tools/signing.ps1', '-Directory', root,
                                  '-Version', VERSION, '-SignTool', a.signtool,
                                  *(['-SignerSha256', a.signer_sha256] if a.signed_dir else [])],
                  ['PASS file identities', *['CHECKED ' + k for k in OWN]])
        require(plain_inputs(root, OWN) == values, 'File changed during signature verification')
        self.report['binaries'] = {k:digest(v) for k,v in values.items()}
        return package, {k:values[k] for k in OWN[1:]}

    def exercise(self, root, package, source, portable):
        a = self.args
        # Tests and DLL come from the verified ZIPs. No installed bundle is replaced.
        src = root / 'src'
        materialize(src, source)
        materialize(src / 'build', {k:package[k] for k in api['BINARY']})
        materialize(root / 'cad', package)
        old = previous_bundle(a.previous, root) if a.previous else None
        self.step('install', [*PS, src/'tests/installer/real.ps1', '-Package', root/'cad'],
                  ['PASS real package'] + (['PASS previous restored'] if old else []))
        if old:
            active = root/'cad/Sandbox/Autodesk/ApplicationPlugins/PlotNib.bundle'
            require(all((active/k).read_bytes() == value for k,value in old.items()), 'Upgrade rollback mismatch')
            self.report['upgrade_from'] = '0.14.0'
        # Check the actual embedded interpreter and offline CLI in the portable edition.
        target = root / 'portable'
        with zipfile.ZipFile(portable) as z:
            for name, value in package.items():
                require(z.read('PlotNib/' + name) == value, 'Portable/CAD mismatch')
            for key in OWN[1:]:
                require(digest(z.read('PlotNib/'+key)) == self.report['binaries'][key], 'Launcher changed')
            z.extractall(target)  # only our immediately generated archive, checked by release.archive
        portable_root = target / 'PlotNib'
        self.step('portable', [portable_root/'runtime/python.exe', '-I', '-B', '-X', 'utf8',
                               portable_root/'tools/live/design.py', '--help'], ['usage:'])
        base = ['--acad-root', a.acad_root, '--template', a.template]
        env = dict(os.environ, PLOTNIB_ACAD=str(a.acad_root), TEMP=str(root), TMP=str(root))
        env.pop('PLOTNIB_TEST_DLL_SHA256', None)
        pinned = dict(env, PLOTNIB_TEST_DLL_SHA256=digest(package[DLL]))
        for test, markers, minimum in [
            ('host', ['PASS: example, origin, integrity, reopen', 'PASS: embedded snapshot'], 2),
            ('workflows', ['120 unsaved moves', 'PASS branches', 'PASS work, undo'], 20),
            ('projects', ['PASS five DWGs', 'PASS COPY vs MIRROR', 'PASS closed project rewind and redo'], 18)
        ]:
            self.step(test, [*PY, src/'tests'/f'{test}.py', *base, '--local-build'], markers, minimum, pinned)
        self.step('live_cad', [*PY, src/'tests/live_cad.py', '--template', a.template],
                  ['PASS AC1027', 'PASS AC1032', 'PASS existing definition'], env=env)
        log = self.step('object_guards', [*PY, src/'tests/native/run.py', *base, '--out-parent', root],
                        ['assertions,', 'denied edits', 'No real proxy sample supplied'], env=env)
        self.report['synthetic_guard_assertions'] = int(re.search(r'PASS (\d+) assertions,',log)[1])

    def run(self):
        self.save()
        a = self.args
        validate_args(a)
        blank = file_sha(a.template)
        console = a.acad_root/'accoreconsole.exe'
        self.report['console_sha256'] = file_sha(console)
        self.report['template_sha256'] = blank
        if not (a.reuse_build or a.signed_dir):
            self.step('regression', [*PS, ROOT/'tests/regression.ps1', '-Python', sys.executable])
            self.step('compile', [*PS, ROOT/'build.ps1', '-Python', sys.executable,
                                  '-AcadRoot', a.acad_root, '-CompileOnly'], ['Built '])
        source, binary = api['check']()
        self.report['source_sha256'] = source_id(source)
        self.report['regression_suites'] = len(json.loads((ROOT/'build/regression.json').read_bytes())['suites'])
        self.step('receipts', [*PY, ROOT/'tests/release_receipts.py'], ['PASS release receipts'])
        probe = self.logs / 'fixture'
        self.step('signing_probe', [*PS, ROOT/'tests/signing_probe.ps1', '-SignTool', a.signtool,
                                    '-OutDir', probe], ['PASS ephemeral signing'])
        compare_pe((probe/'Before.dll').read_bytes(), (probe/'Fixture.dll').read_bytes())
        package, launchers = self.binaries(source, binary)
        cad = api['archive'](self.logs, 'AutoCAD2024-x64', package)
        src = api['archive'](self.logs, 'source', source)
        portable = api['portable'](self.logs, source, package, a.python_embed, launchers=launchers)
        zips = [cad, src, portable]
        checksums = {z.name:file_sha(z) for z in zips}
        scratch = Path(tempfile.mkdtemp(prefix='pn-')).resolve()
        require(not scratch.is_relative_to(ROOT) and not str(scratch).startswith('\\\\'), 'Use a local TEMP outside repo')
        (self.logs/'scratch.log').write_text(str(scratch), encoding='utf8')
        self.exercise(scratch, from_zip(cad, package), from_zip(src, source), portable)
        require(file_sha(a.template) == blank and file_sha(console) == self.report['console_sha256'],
                'Template or host changed during qualification')
        require(api['check']() == (source, binary), 'Sources or compiled files changed')
        if not a.signed_dir:
            require(file_sha(self.logs/'to-sign.zip') == self.report['request_sha256'], 'Request changed')
            (self.logs/'to-sign.zip').rename(self.out/'to-sign.zip')
        self.report['packages'] = checksums
        stage = self.logs / 'stage'
        stage.mkdir()
        for z in zips:
            require(file_sha(z) == checksums[z.name], 'Artifact changed after testing')
            z.rename(stage / z.name)
        (stage/'SHA256SUMS.txt').write_text(''.join(v+'  '+k+'\n' for k,v in checksums.items()),
                                            encoding='ascii', newline='\n')
        stage.rename(self.out/'packages')
        self.report['status'] = 'passed'


def source_id(files):
    return digest(b''.join(k.encode() + b'\0' + sha256(files[k]).digest() for k in sorted(files)))


def main():
    parser = argparse.ArgumentParser(description=__doc__, allow_abbrev=False)
    for key in ('acad-root','template','python-embed'):
        parser.add_argument('--'+key, type=Path, required=True)
    parser.add_argument('--previous', type=Path, help='Official 0.14.0 AutoCAD ZIP for an upgrade/restore drill')
    parser.add_argument('--signtool', type=Path)
    parser.add_argument('--reuse-build', action='store_true', help='Recheck existing regression and compile receipts')
    parser.add_argument('--signed-dir', type=Path)
    parser.add_argument('--baseline', type=Path)
    parser.add_argument('--request-sha256')
    parser.add_argument('--signer-sha256')
    job = Qualification(parser.parse_args())
    try:
        job.run()
    finally:
        if job.report['status'] != 'passed':
            job.report['status'] = 'failed'
        job.report['finished'] = stamp()
        job.save()
        print(job.report['status'], job.out / 'report.json')


if __name__ == '__main__':
    main()
