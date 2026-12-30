"""Identity-blind tests on CAD observations plus deliberately ambiguous controls."""
import unittest
from dataclasses import replace
from review import read
from suggest import Span,suggest

def spans(key):
    data=read()['snapshots'][key]
    # Only these fixtures have known common axes, millimetres and storey.
    assert data['units']=='mm'
    baseline=0 if data['sheet']=='plan' else 900
    return [Span(v['left'],v['right'],v['innerRatio'],v['mirrored'],
                 'L1/south' if v['y']==baseline else '')
            for v in data['blocks'].values()]

class Suggestions(unittest.TestCase):
    def test_reverse_order_no_ids(self):
        self.assertEqual(suggest(spans('plan'),spans('front')[::-1])['suggestions'],[(0,1),(1,0)])
    def test_move_and_width(self):
        for key in ['move','move_fixed','wide','wide_fixed']:
            self.assertEqual(suggest(spans(key),spans('front'))['suggestions'],[(1,1)])
        for a,b in [('move_fixed','front_move'),('wide_fixed','front_wide')]:
            self.assertEqual(suggest(spans(a),spans(b))['suggestions'],[(0,0),(1,1)])
        self.assertEqual(suggest(spans('wide_fixed'),spans('front_alt'))['unresolvedFront'],[0])
    def test_duplicated_location_on_either_sheet(self):
        a,b=spans('plan')[0],spans('front')[0]
        for p,f in [([a,a],[b]),([a],[b,b]),([a,a],[b,b])]:
            result=suggest(p,f)
            self.assertFalse(result['suggestions'])
            self.assertTrue(all(reason=='ambiguous' for _,reason in result['pending']))
    def test_scope_and_geometry(self):
        w=spans('plan')[0]
        for x in [replace(w,scope='L2/south'),replace(w,scope=''),replace(w,mirrored=True),
                  replace(w,left=float('nan')),replace(w,right=w.left),replace(w,ratio=.35)]:
            self.assertFalse(suggest([w],[x])['suggestions'])
        self.assertFalse(suggest(spans('definition'),spans('front'))['suggestions'])
        self.assertEqual(suggest(spans('replace'),spans('front'))['pending'],[(0,'unsupported')])
    def test_sameplace_indistinguishable(self):
        # Sorting removes enumeration order. Geometry cannot prove continuity.
        self.assertEqual(sorted(spans('sameplace'),key=lambda w:w.left),spans('plan'))
        self.assertEqual(len(suggest(spans('sameplace'),spans('front'))['suggestions']),2)
    def test_dense_repetition(self):
        base=spans('plan')[0]
        p=[replace(base,left=1600*i,right=1600*i+1500) for i in range(100)]
        f=p[::-1]
        f.append(p[20])
        r=suggest(p,f)
        self.assertEqual(r['pending'],[(20,'ambiguous')])
        self.assertEqual(r['suggestions'],[(i,99-i) for i in range(100) if i!=20])
    def test_copy_erase(self):
        for k in ('copy','mirror'):
            r=suggest(spans(k),spans('front'))
            self.assertEqual(r['pending'],[(2,'unsupported')])
        for k in ('erase','explode'):
            self.assertEqual(suggest(spans(k),spans('front'))['unresolvedFront'],[0])
