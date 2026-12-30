"""Exercise the browser's portable selection against the CLI, without a network or host."""
from copy import deepcopy
from hashlib import sha256
import json
from pathlib import Path
import runpy
import subprocess

ROOT = Path(__file__).resolve().parents[2]
gen = runpy.run_path(str(ROOT/'tools/assistant/prepare.py'))
sample = runpy.run_path(str(ROOT/'tests/comments/test_comments.py'))
big = runpy.run_path(str(ROOT/'tests/comments/test_selected.py'))
core = gen['core']
selected = gen['selection']


def packet(view, notes, client='generic', *, pretty=False):
    raw = core.compact(view).encode()
    notes = dict(notes, snapshot=sha256(raw).hexdigest())
    text = (json.dumps(notes, indent=2, ensure_ascii=False) + '\r\n') if pretty else core.compact(notes)
    loaded = core.Snapshot(raw, text.encode())
    body = selected['_encode'](loaded)
    clean = selected['Selected'](body, sha256(body).hexdigest())
    data = gen['handoff'](clean, client)
    assert data == gen['handoff'](loaded, client)
    assert not any(word in core.compact(data) for word in [
        'UNPICKED_', 'UNSELECTED', 'SECRET_FOLDER', 'NESTED_TEXT', 'DO_NOT_COPY', 'MARKUP_PRIVATE'])
    return dict(raw=raw.decode(), notes=text, client=client, expected=data)


def main():
    view, original = sample['make']()
    cases = [packet(view, original, name) for name in (
        'generic', 'agy', 'codex', 'local', 'studio-b_42', 'z', 'a' * 32)]
    cases.append(packet(view, original, pretty=True))
    for block in ('format', 'space', 'security', 'structure', 'size', 'unknown'):
        doc = deepcopy(view)
        doc['drawings'][0]['drawing']['trialBlock'] = block
        cases.append(packet(doc, original))
    for value in ('C:\\SECRET_FOLDER\\a.dwg', 'file:MARKUP_PRIVATE', '<i>MARKUP_PRIVATE</i>',
                  'https://MARKUP_PRIVATE', '检查平面 ↔ 剖面\n屋面板', '测量🌲' * 249):
        notes = deepcopy(original)
        notes['comments'][0]['text'] = value
        cases.append(packet(view, notes))
    heavy, opinions = map(json.loads, big['sources']())
    cases.append(packet(heavy, opinions, 'one-person'))
    test = deepcopy(view)
    for rec in test['drawings']:
        d = rec['drawing']
        d.pop('unit', None)
        d['layers'][0]['locked'] = True
        row = d['rows'][0]
        row.update(type='TEXT', text='图元🌲' * 72, origin='DO_NOT_COPY',
                   parts=[[4, 1/64, -3/64, 18.000005, 0, 'NESTED_TEXT', 0, 1, 1]])
        row.pop('placement', None)
        row.pop('block', None)
    cases.append(packet(test, original))
    for start in (1, -1, 10**13 + 1, -(10**13) - 1):
        v = deepcopy(view)
        v['drawings'][0]['drawing']['rows'][0]['parts'] = [
            [0] + [(start + j * 2) / 64 for j in range(i * 16, i * 16 + 16)]
            for i in range(8)]
        cases.append(packet(v, original))
    protected = deepcopy(view)
    row = protected['drawings'][0]['drawing']['rows'][0]
    row.pop('placement', None)
    row.update(partial=True, locked=True, guard='nested-proxy:ACAD_PROXY_ENTITY')
    cases.append(packet(protected, original))
    invalid = ['both', 'prototype', 'constructor', '__proto__', '9', 'a/b', 'X', 'a\n', 'a b', 'one.',
               '对话', 'a' * 33, '\x00', None, 1, [], {}, False, '']
    assert not any(core.valid_client(v) for v in invalid)
    subprocess.run(['node', str(Path(__file__).with_name('check_handoff.cjs'))],
                   input=core.compact(dict(cases=cases, invalid=invalid)).encode(), check=True)


if __name__ == '__main__':
    main()
