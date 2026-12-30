"""Run from this directory with Python 3.10+ and no dependencies."""
import copy, sys, json, sqlite3, unittest
from pathlib import Path
sys.path.insert(0,str(Path(__file__).resolve().parent))
from review import read,review
db=read()
def result(plan,front='front',name='W17'):
    return review(db,plan,front)['objects'][name]

class Review(unittest.TestCase):
    def test_control(self):
        for k in ['plan','return','rollback']:
            self.assertFalse(review(db,k)['toReview'])
        self.assertEqual(db['snapshots']['plan']['sha256'],db['snapshots']['rollback']['sha256'])
        self.assertNotEqual(db['snapshots']['plan']['sha256'],db['snapshots']['return']['sha256'])
    def test_shift_same_width(self):
        w=result('move')
        self.assertEqual(w['changes'],[dict(field='左边位置',base=1500,plan=1800,front=1500)])
        self.assertEqual(set(w['issues']),{'平立面左边位置不一致','窗与墙洞边界不符','尺寸界线未对准窗边'})
        self.assertEqual(set(w['cuts']),{'A','B'})
        self.assertTrue(all(not c['openingMatches'] for c in w['cuts'].values()))
        self.assertEqual(result('move_fixed')['issues'],['平立面左边位置不一致'])
        c=result('move_fixed','front_move')
        self.assertFalse(c['issues'])
        self.assertEqual([v['new'] for v in c['cuts'].values()],['窗外','窗'])
        self.assertTrue(all(v['openingMatches'] for v in c['cuts'].values()))
    def test_scale(self):
        self.assertIn('标注测量值与窗宽不符',result('wide')['issues'])
        self.assertEqual(set(result('wide_fixed')['cuts']),{'B'})
        self.assertEqual(result('wide_fixed','front_wide')['issues'],['复核项目约定的 C1 窗型宽度'])
        other=copy.deepcopy(db)
        other['fixedWidth']=None
        self.assertFalse(review(other,'wide_fixed','front_wide')['objects']['W17']['issues'])
    def test_copy_mirror(self):
        for key in ['copy','mirror']:
            row=review(db,key)
            self.assertEqual(len(row['candidates']),1)
            c=row['candidates'][0]
            self.assertTrue(c['duplicate'])
            self.assertEqual(c['tag'],'W17')
            self.assertEqual(c['mirrored'],key=='mirror')
            self.assertFalse(row['objects']['W17']['changes'])
        self.assertIn('待确认',result('replace')['status'])
    def test_missing_and_ambiguous(self):
        for key in ('erase','rebuild','sameplace','explode'):
            self.assertIn('缺失',result(key)['status'])
            self.assertFalse(result(key)['changes'])
        self.assertIn('分解',result('explode')['issues'][0])
        for key in ('rebuild','sameplace'):
            self.assertEqual(review(db,key)['candidates'][0]['tag'],'W17')
        self.assertEqual(db['snapshots']['sameplace']['blocks']['FE'],db['snapshots']['plan']['blocks']['9D'])
    def test_dimensions(self):
        for key,label in [('drag','尺寸排版'),('dim_text','尺寸文字')]:
            self.assertEqual([v['field'] for v in result(key)['changes']],[label])
            self.assertFalse(result(key)['cuts'])
        self.assertFalse(review(db,'drag')['toReview'])
        self.assertEqual(result('dim_text')['issues'],['覆写文字与实测窗宽不符'])
    def test_definition(self):
        for k in ['W17','W18']:
            self.assertEqual(result('definition',name=k)['changes'],[dict(field='分格比例',base=.5,plan=.4,front=.5)])
            self.assertEqual(result('definition',name=k)['issues'],['平立面分格比例不一致'])
    def test_independent_windows(self):
        self.assertFalse(result('other')['changes'])
        self.assertFalse(result('wide',name='W18')['changes'])
        self.assertEqual(len(result('split')['changes']),2)
        self.assertEqual(len(result('split',name='W18')['changes']),1)
    def test_conflict(self):
        self.assertEqual(result('wide_fixed','front_alt')['conflicts'],[dict(field='宽度',base=1500,plan=1800,front=1700)])
        self.assertFalse(result('wide_fixed','front_wide')['conflicts'])
        self.assertFalse(result('plan','front_wide')['conflicts'])
        self.assertIn('平立面宽度不一致',result('plan','front_wide')['issues'])
    def test_guards(self):
        for field,value in [('units','inch'),('base','outdated'),('originX',5),('sheet','front')]:
            clone=copy.deepcopy(db)
            clone['snapshots']['move'][field]=value
            self.assertTrue(review(clone,'move')['pending'])
            self.assertFalse(review(clone,'move')['objects'])
        clone=copy.deepcopy(db)
        clone['cuts']['X']=1800
        self.assertEqual(review(clone,'move')['objects']['W17']['cuts']['X']['new'],'边界待核')
    def test_rebuild(self):
        # No SQL file is needed to carry an accepted association into a new session.
        con=sqlite3.connect(':memory:')
        try:
            for _ in range(2):
                con.execute('drop table if exists records')
                con.execute('create table records(name text primary key, json text)')
                for key,row in read()['binding'].items():
                    con.execute('insert into records values(?,?)',(key,json.dumps(row)))
                clone=read()
                clone['binding']={k:json.loads(v) for k,v in con.execute('select * from records')}
                self.assertEqual(review(clone,'wide_fixed','front_alt'),review(db,'wide_fixed','front_alt'))
                self.assertFalse(review(clone,'rollback')['toReview'])
        finally:con.close()
    def test_matrix(self):
        for name,s in db['snapshots'].items():
            if s['sheet']!='plan':continue
            for front in ('front','front_move','front_wide','front_alt'):
                self.assertTrue(review(db,name,front)['readOnly'])

if __name__=='__main__':unittest.main(verbosity=2)
