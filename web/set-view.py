"""Bundle an empty viewer for CAD or a separate, pinned, offline tutorial."""
from pathlib import Path
import argparse
import base64
import hashlib
import json

ROOT=Path(__file__).resolve().parent


def read(name):
    return (ROOT/name).read_text(encoding="utf-8")


def standalone(lesson=None):
    template=read("set.template")
    if any(template.count(slot)!=1 for slot in ('@@STYLE@@','@@SCRIPT@@',
            '<meta name="set-sha256" content="">',
            '<script type="application/json" id="set-snapshot">null</script>')):
        raise ValueError('Expected one slot for each resource')
    icons=json.loads(read('vendor/lucide.json'))
    selected={name:icons[name] for name in (
        'Layers','CloudOff','Plus','Scan','Download','SquareDashedMousePointer','FileUp','Clipboard','X','Check')}
    # The static inline icons below are independent geometric UI primitives.
    selected.update(
        Sparkles='<path fill="currentColor" stroke="none" d="M9 2Q8 11 0 12Q8 13 9 22Q10 13 18 12Q10 11 9 2M19 0Q18.5 4.5 14 5Q18.5 5.5 19 10Q19.5 5.5 24 5Q19.5 4.5 19 0M18 15Q17.6 18.6 14 19Q17.6 19.4 18 23Q18.4 19.4 22 19Q18.4 18.6 18 15"/>',
        Crosshair='<circle cx="12" cy="12" r="8"/><path d="M12 1v6m0 10v6M1 12h6m10 0h6"/>',
        Locate='<path d="M20 10c0 6-8 12-8 12S4 16 4 10a8 8 0 0 1 16 0Z"/><circle cx="12" cy="10" r="2.7"/>',
        Edit='<path d="M4 16 17 3a3 3 0 0 1 4 4L8 20l-5 1zM14 6l4 4M14 21h7"/>',
        Split='<rect x="2" y="4" width="20" height="16" rx="2"/><path d="M12 4v16"/>',
        Trash='<path d="M3 6h18M9 6V3h6v3M6 6l1 15h10l1-15M10 10v7m4-7v7"/>',
        Lock='<rect x="5" y="10" width="14" height="11" rx="2"/><path d="M8 10V7a4 4 0 0 1 8 0v3m-4 4v3"/>',
        Minus='<path d="M5 12h14"/>')
    code=['"use strict";','const pictograms='+json.dumps(selected,separators=(',',':'))+';',
          'const walkthrough='+json.dumps(lesson,separators=(',',':'))+';']
    common, sep, _=read('geometry.js').partition('function relocateSymbol(')
    if not sep or 'function drawRow(' not in common or 'function validateOperation(' not in common:
        raise ValueError('Expected shared view geometry')
    code.append(common)
    # File and clipboard clients see exactly the same instructions as the desktop tool.
    guide=json.loads((ROOT.parent/'tools/set-comments/handoff.json').read_text(encoding='utf-8'))
    if set(guide)!={'instructions','rules'} or set(guide['rules'])!={'edits','reply'} or not all(
            type(value) is str and value.strip() for value in [guide['instructions'],*guide['rules'].values()]):
        raise ValueError('Invalid assistant guide')
    code.append('const handoffGuide='+json.dumps(guide,separators=(',',':'))+';')
    for filename in ('view.js','criteria.js','trial.js','set-model.js','set-check.js','set-canvas.js','set-edits.js','set-handoff.js','studio.js','set-app.js'):
        code.append(read(filename))
    script='(function(){\n'+'\n'.join(code)+'\n})();'
    style=read('set-view.css')+'\n'+read('set-handoff.css')+'\n'+read('studio.css')
    if '</script' in script.lower() or '</style' in style.lower():
        raise ValueError('Unsafe resource contents')
    return template.replace('@@STYLE@@',style).replace('@@SCRIPT@@',script)


def tutorial():
    """Reproducible first run. Never embed user files or a local session in the installer."""
    names={'view.json':'944cea137236ac96dbe32614fd566753f853c2a6c640702e815d833866806964',
           'comments.json':'5e39bc719ae988a8503d0e2073b9e144f531ea9e8827c51e4188fe4d49185cc4',
           'edits-generic.json':'2b238632426fcaa73eefae8f878852358f50ac08c9f2761321add368106a92cb'}
    raw={key:(ROOT/'lesson'/key).read_bytes() for key in names}
    if any(hashlib.sha256(raw[k]).hexdigest()!=names[k] for k in names) or b'<' in raw['view.json']:
        raise ValueError('Expected the approved anonymous five-sheet example')
    note=json.loads(raw['comments.json'])
    result=json.loads(raw['edits-generic.json'])
    if note['snapshot']!=names['view.json'] or result['snapshot']!=note['snapshot'] or result['commentsSha256']!=names['comments.json']:
        raise ValueError('Tutorial selection or answer no longer matches')
    sample={'notes':base64.b64encode(raw['comments.json']).decode('ascii'),
            'edits':base64.b64encode(raw['edits-generic.json']).decode('ascii'),
            'goal':'只对以下两条拟定试改。第 1 条将平面和剖面的 ADMIN 同步改为 LOBBY。第 2 条把桌椅一起向右移 100 毫米，不复制。'}
    return (standalone(sample)
            .replace('name="set-sha256" content=""','name="set-sha256" content="'+names['view.json']+'"')
            .replace('id="set-snapshot">null','id="set-snapshot">'+raw['view.json'].decode('utf-8')))


if __name__=='__main__':
    parser=argparse.ArgumentParser(description=__doc__)
    parser.add_argument('outfile',type=Path)
    parser.add_argument('--tutorial',action='store_true')
    args=parser.parse_args()
    dest=args.outfile
    content=(tutorial() if args.tutorial else standalone()).encode('utf8')
    dest.write_bytes(content)
    print(dest,len(content))
