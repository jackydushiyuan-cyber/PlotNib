"""Run after regression and build. Only point --root at a trusted source checkout.

python -I -B -X utf8 tests/release_receipts.py [--previous-build PATH]

Optional PATH is an earlier build directory with the same version, templates
and test suite names. Without it, use synthetic bytes in the disposable copy.
"""
import argparse
from hashlib import sha256
import json
import os
from pathlib import Path
import runpy
import tempfile


def read(root, name):
    path = root / name
    if '..' in path.parts or not path.is_relative_to(root) or path.resolve(strict=True) != path:
        raise ValueError(f'Expected a plain input under the selected root: {name}')
    return path.read_bytes()


def exercise(root, old, work):
    def copy(name):
        data = read(root, name)
        dest = work / name
        if '..' in dest.parts or not dest.is_relative_to(work):
            raise ValueError(name)
        dest.parent.mkdir(parents=True, exist_ok=True)
        dest.write_bytes(data)

    copy('release.py')
    copy('PackageContents.xml')
    api = runpy.run_path(str(work / 'release.py'))
    for name in api['SOURCE'] + api['COMMON']:
        if name not in ('release.py', 'PackageContents.xml'):
            copy(name)
    for name in api['BINARY'] + ['inputs.sha256', 'regression.sha256', 'regression.json', 'office.bin']:
        copy('build/' + name)

    check = api['check']
    _, package = check()
    files = api['FILES']
    dll = 'PlotNib.bundle/' + files[1]
    receipt = 'bundle.sha256'
    report = 'regression.json'
    live = (work / 'build' / report).read_bytes()
    if old:
        other, paired, previous = (read(old, name) for name in (dll, receipt, report))
    else:
        other = package[dll] + b'\nSynthetic test payload\n'
        paired = package[receipt].replace(sha256(package[dll]).hexdigest().upper().encode(),
                                          sha256(other).hexdigest().upper().encode())
        previous = live + b'\n'
    # The two alternate artifacts should each pass the old, independent checks.
    bundle = {f: package['PlotNib.bundle/' + f] for f in files}
    bundle[files[1]] = other
    api['signed_list'](paired, set(files), bundle, 'alternate bundle')
    before, after = json.loads(previous), json.loads(live)
    if (other == package[dll] or previous == live or before['status'] != 'passed'
            or [(s['name'], s['status']) for s in before['suites']] !=
               [(s['name'], s['status']) for s in after['suites']]):
        raise ValueError('Use a different successful build with the same suite list.')

    def rejected(changes, message):
        originals = {work / name: (work / name).read_bytes() for name in changes}
        try:
            for name, data in changes.items():
                (work / name).write_bytes(data)
            check()
        except ValueError as error:
            if message not in str(error):
                raise
            print('PASS', error)
        else:
            raise AssertionError('Unexpected acceptance: ' + message)
        finally:
            for path, contents in originals.items():
                path.write_bytes(contents)

    rejected({'build/' + dll: other, 'build/' + receipt: paired}, 'Changed since build: build/bundle.sha256')
    rejected({'build/' + report: previous}, 'Changed since regression: build/regression.json')
    rejected({'LICENSE': b'Apache License\n'}, 'Incorrect license: LICENSE')
    rejected({'THIRD_PARTY_NOTICES.md': b'Incomplete\n'}, 'Incomplete third-party notices')
    for file in ('LICENSE', 'THIRD_PARTY_NOTICES.md', 'web/vendor/LUCIDE-LICENSE.txt',
                 'web/vendor/COPYING.GPLv3'):
        incomplete = dict(package)
        del incomplete[file]
        try:
            api['check_notices'](incomplete)
        except ValueError as error:
            if file not in str(error):
                raise
            print('PASS', error)
        else:
            raise AssertionError('Missing license accepted: ' + file)
    # A source-only file can be present on disk and missing from both binary editions.
    for ref in ('tests/office/seats/README.md', 'tests/set/README.md'):
        reduced = dict(package)
        del reduced[ref]
        try:
            api['check_doc_links'](reduced)
        except ValueError as error:
            if 'Missing local documentation target:' not in str(error) or ref not in str(error):
                raise
            print('PASS', error)
        else:
            raise AssertionError(f'Accepted a broken documentation link to {ref}')
    rejected({'README.md': (work / 'README.md').read_bytes() + b'\n[code](src/Commands.cs)\n'},
             'Missing local documentation target: README.md -> src/Commands.cs')
    for name, label in [('src/Commands.cs', 'build'), ('tools/set-comments/handoff.json', 'build'),
                        ('web/set-handoff.js', 'build'), ('tests/installer/run.ps1', 'regression')]:
        rejected({name: (work / name).read_bytes() + b'\n'}, f'Changed since {label}: {name}')
    for name, output, label in [('build/inputs.sha256', receipt, 'build'),
                                ('build/regression.sha256', report, 'regression')]:
        lines = (work / name).read_bytes().splitlines(keepends=True)
        legacy = b''.join(line for line in lines if not line.rstrip().endswith(b'  build/' + output.encode()))
        rejected({name: legacy}, f'Missing {label} inputs')
    check()
    print('PASS release receipts and restored snapshot')


if __name__ == '__main__':
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument('--root', type=Path, default=Path(__file__).resolve().parents[1])
    parser.add_argument('--previous-build', type=Path)
    args = parser.parse_args()
    root = args.root.resolve(strict=True)
    old = args.previous_build.resolve(strict=True) if args.previous_build else None
    parent = Path(os.getenv('TMPDIR') or os.getenv('TEMP') or os.getenv('TMP') or tempfile.gettempdir()).resolve(strict=True)
    if parent.is_relative_to(root) or (old and parent.is_relative_to(old)):
        raise ValueError('Choose a temporary folder outside the input trees.')
    with tempfile.TemporaryDirectory(prefix='dt-release-', dir=parent) as tmp:
        exercise(root, old, Path(tmp))
