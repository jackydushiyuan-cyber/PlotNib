"""Ship a single offline design board and the same geometry to AutoCAD."""
import base64
import hashlib
import json
from pathlib import Path
import sys

WEB = Path(__file__).resolve().parent
sys.path.insert(0, str(WEB))
sys.path.insert(0, str(WEB.parent / "tests/office"))
import pack
import office


def resources(default):
    return [default if n == 4 else pack.build(n // 4 - 1, (2900, 4200)[(n // 2) % 2], bool(n % 2))[0]
            for n in range(12)]


def geometry(variants):
    # Never let a user-supplied proposal or screenshot contribute SVG geometry.
    # Intern common sheets and records across the 12 AutoCAD resources.
    items, sheets, cases = {}, {}, []
    for i, packed in enumerate(variants):
        raw = office.unpack(packed)
        prim = [items.setdefault(tuple(v), len(items)) for v in raw['items']]
        pages = []
        for slot, members, entities in raw['sheets']:
            key = (slot, tuple(prim[v] for v in members), tuple(prim[v] for v in entities))
            pages.append(sheets.setdefault(key, len(sheets)))
        cases.append({key: [pages[v] for v in vs] for key, vs in raw['cases'].items()})
    if len(cases) != 12 or any(len(t) != 210 for t in cases):
        raise ValueError('Missing design alternatives')
    return dict(items=list(items), sheets=list(sheets), alternatives=cases)


def standalone(variants):
    sample = (WEB / 'concept-comparison.png').read_bytes()
    if not sample.startswith(b'\x89PNG\r\n\x1a\n') or len(sample)>3*1024**2:
        raise ValueError('Invalid reference image')
    icons = json.loads(office.read('vendor/lucide.json'))
    icons['Minus'] = icons['Plus'].split('/>', 1)[0] + '/>'
    icons['Lock'] = '<rect x="5" y="10" width="14" height="11" rx="2"/><path d="M8 10V7a4 4 0 0 1 8 0v3"/>'
    icons['Unlock'] = icons['Lock'].replace('8 0v3','8 0')
    payload = dict(geometry=geometry(variants), icons=icons, ref=hashlib.sha256(sample).hexdigest())
    script = ['(()=>{"use strict";', 'const board='+json.dumps(payload,separators=(',',':'))+';']
    script.extend(office.read(name+'.js') for name in ('criteria','office-view','concept-model','concept'))
    script.append('})();')
    code = '\n'.join(script)
    if '</script' in code.lower():
        raise ValueError('Invalid script')
    result = (office.read('concept.template')
              .replace('@@IMAGE@@',base64.b64encode(sample).decode())
              .replace('@@STYLE@@',office.read('concept.css'))
              .replace('@@LICENSE@@',office.read('vendor/LUCIDE-LICENSE.txt').replace('<','&lt;'))
              .replace('@@JS@@',code))
    if len(result.encode())>=8*1024**2:
        raise ValueError('Oversized design page')
    return result


if __name__=='__main__':
    out=Path(sys.argv[1])
    variants=resources((out/'office.bin').read_bytes())
    for n,packed in enumerate(variants):
        if n!=4:
            (out/f'concept-{n}.bin').write_bytes(packed)
    page=standalone(variants).encode()
    (out/'concept.html').write_bytes(page)
    print('DWGCONCEPT: 12 x 210 designs,',len(page),'bytes')
