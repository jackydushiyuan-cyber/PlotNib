"""Explicit, offline regression of the optional DWG worker; no fixtures are bundled."""
import argparse
import hashlib
import json
import os
from pathlib import Path
import re
import runpy
import shutil
import subprocess
import time

HERE = Path(__file__).resolve().parent
WEB = HERE.parents[1] / 'web'


def read_sample(directory, name, item):
    path = directory / name
    if not path.exists():
        path = directory / item.get('cache', name + '.bin')
    if path.parent != directory or path.is_symlink() or not path.is_file():
        raise ValueError('missing regular sample file')
    with path.open('rb') as stream:
        data = stream.read(item['bytes'] + 1)
    if len(data) != item['bytes'] or data[:6] != item['header'].encode('ascii'):
        raise ValueError('size or DWG header mismatch')
    if hashlib.sha256(data).hexdigest() != item['sha256']:
        raise ValueError('SHA-256 mismatch')
    return data


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument('--samples', type=Path, required=True, help='directory of extracted drawings')
    parser.add_argument('--decoder', type=Path, required=True, help='original libredwg-web 0.9.15 tgz')
    parser.add_argument('names', nargs='*', help='exact names from samples.json (default: all)')
    args = parser.parse_args()
    manifest = json.loads((HERE / 'samples.json').read_bytes())
    names = args.names or list(manifest)
    if not names or not set(names) <= manifest.keys():
        parser.error('select samples by exact name from samples.json')
    node = shutil.which('node')
    if not node or not args.samples.is_dir() or not args.decoder.is_file():
        parser.error('need Node.js, a local sample directory and a decoder tgz')

    # Use the production bundler, including its pinned archive digest and bindings.
    payload = runpy.run_path(str(WEB / 'bundle.py'))['payload']
    slots, _ = payload(args.decoder)
    assets = re.search(r'id="dwg-worker">([^<]+)</script>', slots).group(1)
    geometry = (WEB / 'geometry.js').read_text(encoding='utf-8')
    probe = HERE / 'probe.cjs'
    cmd = [node, '--permission', '--allow-fs-read=' + str(probe),
           '--max-old-space-size=1536', str(probe)]
    env = {'SystemRoot': os.environ['SystemRoot']} if os.name == 'nt' else {}
    failures = 0
    for name in names:
        item = manifest[name]
        start = time.monotonic()
        try:
            data = read_sample(args.samples, name, item)
            # Feed the verified bytes directly. Node never reopens a drawing by path.
            header = dict(assets=assets, geometry=geometry, name=name,
                          sha=item['sha256'], expect=item['expect'])
            packet = json.dumps(header).encode() + b'\n' + data
            result = subprocess.run(cmd, input=packet, capture_output=True, env=env, timeout=70)
            if result.returncode:
                detail = result.stderr.decode('utf-8', 'replace')[:500]
                raise ValueError(f'Node exit {result.returncode}: {detail}')
            summary = json.loads(result.stdout)
            print(f'PASS {name} ({time.monotonic()-start:.1f}s) {summary}', flush=True)
        except (OSError, ValueError, subprocess.TimeoutExpired) as exc:
            failures += 1
            print(f'FAIL {name}: {exc}', flush=True)
    print(f'{len(names)-failures}/{len(names)} matched')
    return int(bool(failures))


if __name__ == '__main__':
    raise SystemExit(main())
