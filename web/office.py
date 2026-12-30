"""Build a self-contained parameter editor from the exact OfficeData DLL resource."""
from __future__ import annotations
import argparse
import gzip
import hashlib
import io
import json
from pathlib import Path
import struct
import sys

WEB = Path(__file__).resolve().parent


def read(name):
    return (WEB / name).read_text(encoding='utf-8')


def unpack(data):
    """Read the fixed, trusted build artifact once. No DWG parser is shipped."""
    stream = io.BytesIO(gzip.decompress(data))
    if stream.read(5) != b'DTOF\x02':
        raise ValueError('OfficeData version mismatch')
    layers = [list(stream.read(2)) for _ in range(6)]

    def take(fmt):
        return struct.unpack('<' + fmt, stream.read(struct.calcsize('<' + fmt)))

    def count():
        return take('H')[0]

    def indices():
        return take(str(count()) + 'H')

    items = []
    for _ in range(count()):
        kind, layer = take('BB')
        record = [kind, layer, *take({1:'4d', 2:'4d', 3:'3d', 4:'5d', 5:'4d', 6:'2dB'}[kind])]
        if kind == 5:
            record.append(stream.read(take('B')[0]).decode('ascii'))
        items.append(record)
    sheets = []
    for _ in range(count()):
        slot, edit = take('BH')
        members, entities = indices(), indices()
        if not 0 <= slot < 5 or edit >= len(entities) or max(members + entities) >= len(items):
            raise ValueError('Bad layout index')
        # Browser strokes belong to the same measured chains consumed by the CAD writer.
        last = 0
        for _ in range(count()):
            start, stop, n, vertical, origin, row, height = take('HHBBddd')
            if not (last <= start < stop <= len(entities) and 2 <= n <= 64 and stop-start == 3*n
                    and vertical in (0,1) and origin != row and height > 0):
                raise ValueError('Bad dimension chain')
            values = take('d'*n)
            if any(a >= b for a,b in zip(values, values[1:])):
                raise ValueError('Unordered dimensions')
            last = stop
        sheets.append([slot, members, entities])
    cases = {}
    for _ in range(count()):
        w, h, s, *views = take('8H')
        if [sheets[i][0] for i in views] != list(range(5)):
            raise ValueError('View order mismatch')
        cases[f'{w}/{h}/{s}'] = views
    if len(cases) != 210 or stream.read():
        raise ValueError('Unexpected parameter table')
    return dict(sha=hashlib.sha256(data).hexdigest(), layers=layers, items=items, sheets=sheets, cases=cases)


def standalone(data=None):
    if data is None:
        sys.path.insert(0, str(WEB.parent / 'tests/office'))
        import pack
        data = pack.build()[0]
    payload = json.dumps(unpack(data), ensure_ascii=True, separators=(',', ':'))
    icons = json.loads(read('vendor/lucide.json'))
    # Adapt the existing Lucide Plus glyph to its companion zoom-out control.
    icons['Minus'] = icons['Plus'].split('/>', 1)[0] + '/>'
    glyphs = {n: icons[n] for n in ('Layers','CloudOff','FileUp','Download','RotateCcw',
                                    'ChevronDown','FolderOpen','Minus','Plus','Scan','Check','X')}
    js = ['(()=>{"use strict";', 'const officeGeometry='+payload+', glyphs='+json.dumps(glyphs)+';']
    js.extend(read(name+'.js') for name in ('criteria','office-data','office-view','office-rules','office'))
    js.append('})();')
    code = '\n'.join(js)
    if '</script' in code.lower():
        raise ValueError('Unsafe HTML script end')
    license_text = 'Lucide 1.8.0\n' + read('vendor/LUCIDE-LICENSE.txt').replace('<','&lt;')
    return (read('office.template').replace('@@STYLE@@', read('office.css'))
            .replace('@@LICENSE@@', license_text).replace('@@JS@@', code))


if __name__ == '__main__':
    args = argparse.ArgumentParser(description=__doc__)
    args.add_argument('output', type=Path)
    args.add_argument('--data', type=Path)
    a = args.parse_args()
    a.output.parent.mkdir(parents=True, exist_ok=True)
    a.output.write_text(standalone(a.data.read_bytes() if a.data else None), encoding='utf8', newline='\n')
    print(a.output, a.output.stat().st_size)
