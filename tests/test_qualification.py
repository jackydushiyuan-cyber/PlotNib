"""Release invariants without installed AutoCAD, certificates or network access."""
import json
from pathlib import Path
import struct
import sys
import tempfile
import unittest
import zipfile

sys.path[:0] = [str(Path(__file__).resolve().parent), str(Path(__file__).resolve().parents[1]/'tools')]
import host
import qualify as q


def images(magic=0x20b):
    raw = bytearray(512)
    raw[:2] = b'MZ'
    struct.pack_into('<I', raw, 60, 128)
    raw[128:132] = b'PE\0\0'
    struct.pack_into('<H', raw, 152, magic)
    signed = bytearray(raw)
    struct.pack_into('<I', signed, 152+64, 100)
    struct.pack_into('<II', signed, 152+(112 if magic == 0x20b else 96)+32, len(raw), 16)
    signed.extend(struct.pack('<IHH', 16, 0x200, 2) + b'notacert')
    return bytes(raw), bytes(signed)


class QualificationTests(unittest.TestCase):
    def test_host(self):
        code = f'PN_BUILD {q.VERSION}.0 core\nPN_SHA256 ' + 'a'*64 + '\n'
        host.verify_identity(code, 'a'*64)
        for bad in ['',code*2,code.replace('core','desktop'),code.replace(q.VERSION,'0.0.0'),
                    code.replace('a'*64, 'b'*64)]:
            with self.assertRaises(RuntimeError):
                host.verify_identity(bad, 'a'*64)

    def test_proof(self):
        log = 'PASS module\nVERIFIED_HOST 145 removed\nVERIFIED_HOST 112 clean\n'
        info = q.parse_evidence(log, ['PASS module'], 2)
        self.assertEqual(info, dict(module_checks=2, recovered_redirects=1))
        for markers,minimum in [(['PASS other'],1), ([],3)]:
            with self.assertRaises(ValueError):
                q.parse_evidence(log, markers, minimum)

    def test_pe_change_is_separate_from_windows_trust(self):
        for magic in (0x10b, 0x20b):
            raw, signed = images(magic)
            q.compare_pe(raw, signed)
            for position in [60, 90, 260, 402, 504, 518]:
                modified = bytearray(signed)
                modified[position] ^= 1
                with self.assertRaises(ValueError):
                    q.compare_pe(raw, modified)
            for bad in (raw, signed[:-1], signed+b'xxx'):
                with self.assertRaises(ValueError):
                    q.compare_pe(raw, bad)

    def test_receipts(self):
        base = {'PlotNib.bundle/'+name:b'abc' for name in q.api['FILES']}
        new = q.update_bundle(base,b'signed')
        self.assertEqual(base[q.DLL], b'abc')
        self.assertIn(q.digest(b'signed').upper().encode(), new['bundle.sha256'])
        self.assertEqual(new[q.DLL],b'signed')

    def test_closed_set(self):
        with tempfile.TemporaryDirectory() as td:
            p = Path(td)/'test.zip'
            with zipfile.ZipFile(p, 'w') as z:
                z.writestr('PlotNib/ok', b'value')
            self.assertEqual(q.from_zip(p, {'ok':b'value'}), {'ok':b'value'})
            with self.assertRaises(ValueError):
                q.from_zip(p, {'ok':b'changed'})
            with zipfile.ZipFile(p,'a') as z:
                z.writestr('PlotNib/other',b'')
            with self.assertRaises(ValueError):
                q.from_zip(p, {'ok':b'value'})
            with self.assertRaises(ValueError):
                q.previous_bundle(p,Path(td))

    def test_wrong_build_rejected(self):
        values = {k:k.encode() for k in q.OWN}
        with tempfile.TemporaryDirectory() as td:
            root = Path(td)
            key = q.request(root/'to-sign.zip', values)
            record = dict(status='passed',channel='unsigned-preview',version=q.VERSION,
                          request_sha256=key,source_sha256='tree',
                          binaries={k:q.digest(v) for k,v in values.items()})
            report = root/'report.json'
            report.write_text(json.dumps(record))
            self.assertEqual(q.check_baseline(root,'tree',values[q.OWN[0]],key),values)
            for args in [('tree',b'other',key), ('old',values[q.OWN[0]],key), ('tree',values[q.OWN[0]],'0'*64)]:
                with self.assertRaises(ValueError):
                    q.check_baseline(root,*args)
            record['status']='failed'
            report.write_text(json.dumps(record))
            with self.assertRaises(ValueError):
                q.check_baseline(root,'tree',values[q.OWN[0]],key)

    def test_incomplete_return(self):
        with tempfile.TemporaryDirectory() as td:
            for key in q.OWN:
                (Path(td)/key).write_bytes(b'fixture')
            self.assertEqual(len(q.plain_inputs(Path(td),q.OWN)),3)
            (Path(td)/'extra').touch()
            with self.assertRaises(ValueError):
                q.plain_inputs(Path(td),q.OWN)


if __name__ == '__main__':
    unittest.main(verbosity=2)
