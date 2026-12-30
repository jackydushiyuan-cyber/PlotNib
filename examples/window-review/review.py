"""Offline, read-only engineering relationship experiment. Only the bundled observations are supported."""
from pathlib import Path
import argparse, json, math, sys
HERE = Path(__file__).resolve().parent

def read():
    return json.loads((HERE / 'observations.json').read_text(encoding='utf8'))

def same(a,b):
    return math.isclose(a,b,abs_tol=.01,rel_tol=0)

def pair(a,b):
    return all(same(x,y) for x,y in zip(a,b)) and len(a)==len(b)==2

def intersect(w,x):
    if same(x,w['left']) or same(x,w['right']):
        return '边界待核'
    return '窗' if w['left'] < x < w['right'] else '窗外'

def review(project, plan='plan', front='front'):
    snapshots=project['snapshots']
    p,f=snapshots[plan],snapshots[front]
    bp,bf=snapshots['plan'],snapshots['front']
    out=dict(toReview=True,plan=plan,front=front,readOnly=True,project=project['project'],
             versions=[p['sha256'],f['sha256']],objects={},candidates=[],pending=[])
    if project['format']!=1 or any(
        now['sheet']!=role or now['units']!='mm' or now['base']!=base['sha256']
        or now['originX']!=base['originX']
        for role,now,base in [('plan',p,bp),('front',f,bf)]):
        out['pending'].append('基线、视图、单位或原点不符，须重新关联')
        return out
    for role,current,baseline in [('plan',p,bp),('front',f,bf)]:
        for key,b in current['blocks'].items():
            if key not in baseline['blocks']:
                out['candidates'].append(dict(sheet=role,handle=key,tag=b['tag'],mirrored=b['mirrored'],
                    duplicate=bool(b['tag']) and sum(v['tag']==b['tag'] for v in current['blocks'].values())>1,
                    decision='新图元待确认，暂不计为新增实例'))
    for key,link in project['binding'].items():
        row=out['objects'][key]=dict(changes=[],issues=[],cuts={},conflicts=[],status='已关联')
        before=bp['blocks'][link['plan']]
        prior=bf['blocks'][link['front']]
        a=p['blocks'].get(link['plan'])
        b=f['blocks'].get(link['front'])
        if not a or not b:
            row['status']='原表达缺失，待重新关联'
            if not a and p['lines']>bp['lines']:
                row['issues'].append('新增线段，检查是否已分解')
            continue
        if any(v['name']!=base['name'] or v['tag']!=base['tag'] or v['mirrored']!=base['mirrored']
               or not same(v['y'],base['y']) for v,base in [(a,before),(b,prior)]):
            row['status']='朝向、来源或基准线变化，待确认'
            continue
        if any(abs(before[k]-prior[k])>1e-5 for k in ('left','width','innerRatio')):
            row['status']='基线自身不一致，待确认'
            continue
        changes=row['changes']
        issues=row['issues']
        for field,title in [('left','左边位置'),('width','宽度'),('innerRatio','分格比例')]:
            equal=(lambda x,y:abs(x-y)<1e-5) if field=='innerRatio' else same
            a_changed=not equal(before[field],a[field])
            b_changed=not equal(prior[field],b[field])
            if a_changed or b_changed:
                changes.append(dict(field=title,base=before[field],plan=a[field],front=b[field]))
            if not equal(a[field],b[field]):
                if a_changed and b_changed:
                    row['conflicts'].append(dict(field=title,base=before[field],plan=a[field],front=b[field]))
                else:
                    issues.append('平立面'+title+'不一致')
        i,j=link['wallPair']
        opening=[p['walls'][i][1],p['walls'][j][0]]
        ends=[a['left'],a['right']]
        if not pair(opening,ends):
            issues.append('窗与墙洞边界不符')
        if project.get('fixedWidth') is not None and any(not same(v['width'],project['fixedWidth']) for v in [a,b]):
            issues.append('复核项目约定的 C1 窗型宽度')
        if 'dimension' in link:
            dim=p['dim']
            if not pair(dim['ends'],ends):
                issues.append('尺寸界线未对准窗边')
            if not same(dim['measurement'],a['width']):
                issues.append('标注测量值与窗宽不符')
            if dim['text']!=bp['dim']['text']:
                changes.append(dict(field='尺寸文字',old=bp['dim']['text'],new=dim['text']))
            if dim['text'] not in ('<>',''):
                try:
                    if not same(float(dim['text']),a['width']):
                        issues.append('覆写文字与实测窗宽不符')
                except ValueError:
                    issues.append('覆写文字待核')
            if not pair(dim['position'],bp['dim']['position']) and pair(dim['ends'],bp['dim']['ends']):
                changes.append(dict(field='尺寸排版',old=bp['dim']['position'],new=dim['position']))
        for label,x in project['cuts'].items():
            old,new=intersect(before,x),intersect(a,x)
            if old!=new or '边界待核' in (old,new):
                row['cuts'][label]=dict(x=x,old=old,new=new,openingMatches=pair(opening,ends))
    out['toReview']=bool(out['candidates'] or out['pending'] or any(
        o['issues'] or o['conflicts'] or o['cuts'] or o['status']!='已关联' for o in out['objects'].values()))
    return out

if __name__=='__main__':
    sys.stdout.reconfigure(encoding='utf8')
    db=read()
    parser=argparse.ArgumentParser(description='只读比较一对已注册的样图观测')
    for role in ('plan','front'):
        parser.add_argument('--'+role,default=role,choices=[name for name,item in db['snapshots'].items() if item['sheet']==role])
    args=parser.parse_args()
    print(json.dumps(review(db,args.plan,args.front),ensure_ascii=False,indent=2))
