// Local data only. No browser, CAD installation or external JavaScript packages.
const fs=require('node:fs'),path=require('node:path'),vm=require('node:vm'),assert=require('node:assert/strict');
const read=f=>fs.readFileSync(path.join(__dirname,'../web',f),'utf8');
const api=vm.runInNewContext(read('geometry.js')+'\nconst icon=()=>"";\n'+read('criteria.js')+'\n'+
  read('window-criteria.js')+'\n'+read('windows.js')+
  '\n;({winReadEvidence,validateWinReport,winDiagram,winClass,winDetail,winBrief,winCut,winStates,winSpec,winAssess,winRuleEvidence})',
  {crypto:require('node:crypto').webcrypto,TextEncoder,TextDecoder});
const metric=(w,d)=>({Left:-300,Right:w-300,Divisions:d});
const hash=c=>c.repeat(64),axis={X:100,Y:900,Degrees:0};
const row={
  PlanName:'A-drawing.dwg',FrontName:'B-drawing.dwg',PlanHandle:'A1',FrontHandle:'BF',
  PlanLabel:'Frame',FrontLabel:'Facade',Reason:'updated shape',Scope:'Floor-1',
  PlanAxis:axis,FrontAxis:axis,Plan:metric(1800,[.5]),Front:metric(1700,[.5]),
  OldPlan:metric(1500,[.5]),OldFront:metric(1500,[.5]),Status:'conflict',Inherited:false,
  Link:hash('c'),SourceHeadId:null,Stale:true
};
const r={Format:'plotnib/window-review/1',Code:'p0002',Mode:'links',ProjectId:hash('e'),
  LinkHead:hash('2'),ReadOnly:true,Sheets:[{Key:row.PlanName,Value:hash('a')},{Key:row.FrontName,Value:hash('b')}],
  Rows:[row],Warnings:[]};
const ok=d=>api.validateWinReport(d,hash('f'));
assert.equal(ok(r),r);
assert.equal(api.winClass(row),'diff');
const html=api.winDetail(r,row,0);
for(const str of ['-100','1800','1700','改动冲突','版本已变','class="previous"'])assert(html.includes(str),str);
assert(!/undefined|NaN/.test(html));
assert.equal(api.winCut(metric(900,[])),'无中挺');
assert.equal(api.winCut(metric(900,null)),'待核');
assert.equal(api.winCut(metric(900,[1/3,2/3])),'300 / 600');
const blind={...row,Status:'boundary',Stale:false,Plan:metric(1500,null),Front:metric(1500,[.5])};
ok({...r,Rows:[blind]});
assert.equal(api.winClass(blind),'limit');
assert(api.winDiagram(blind).includes('分格待核'));
const missing={...row,Status:'missing',Front:null};
assert(api.winDiagram(missing).includes('无可用测量'));
const one={...row,Status:'unmatched',Plan:null,PlanAxis:null,PlanHandle:null,OldPlan:null,OldFront:null,Link:null,Stale:false};
ok({...r,Rows:[one],Mode:'suggestions',LinkHead:''});
const record=JSON.parse(api.winBrief(r,one));
assert.equal(record.plan.baseline,null);
assert.equal(record.plan.handle,null);
ok({...r,Rows:[],Sheets:[],Warnings:['empty']});
const hostile='<img src=x onerror=alert(42)>&"';
const evil={...row,PlanName:hostile,FrontLabel:hostile,Scope:hostile,Reason:hostile};
const alt={...r,Sheets:[{Key:hostile,Value:hash('a')},r.Sheets[1]],Rows:[evil,row]};
const rendered=api.winDetail(alt,evil,0);
assert(!rendered.includes('<img'));
assert(rendered.includes('&lt;img'));
const evidence=api.winBrief(alt,evil);
assert(!evidence.includes('<img')&&!evidence.includes(row.FrontName)&&!evidence.includes(row.PlanName)&&
  !evidence.includes(row.Scope)&&!evidence.includes('Facade'));
const obs=JSON.parse(evidence);
assert.deepEqual(obs.plan.observed,{left:-300,right:1500,divisions:[.5]});
assert.equal(obs.plan.sha256,hash('a'));
assert(obs.stale&&obs.readOnly);
for(const mod of [{ReadOnly:false},{Sheets:[r.Sheets[1]]},{Sheets:[...r.Sheets,r.Sheets[0]]},{Mode:'write'},{Rows:new Array(200001)},
    {Format:'unknown'},{ProjectId:'?'},{Warnings:[null]},{Code:42}]){
  assert.throws(()=>ok({...r,...mod}));
}
for(const mod of [{Status:'constructor'},{Status:'__proto__'},{Status:'xyz'},{Plan:null},{FrontName:row.PlanName},
    {PlanHandle:'42"x'},{PlanHandle:10},{Inherited:'yes'},{Front:metric(100,[1])},{OldPlan:metric(1500,[.5,.5])},
    {OldPlan:metric(1500,[.25,.1])},{OldPlan:metric(1500,[NaN])},{Status:'current'},{Status:'exact',Stale:false,Plan:metric(1500,null)},
    {Front:metric(-10,[])},{Front:{Left:5,Right:'6'}},{FrontAxis:{...axis,X:Infinity}},{Link:'a'},{PlanName:[]}]){
  assert.throws(()=>ok({...r,Rows:[{...row,...mod}]}));
}
const real=fs.readFileSync(path.join(__dirname,'bridge/demo.json'),'utf8');
const sha=v=>require('node:crypto').createHash('sha256').update(v).digest('hex');
(async()=>{
  const doc=await api.winReadEvidence(real,sha(real));ok(doc);
  await assert.rejects(api.winReadEvidence(real+' ',sha(real)));
  const duplicate=real.replace('"Code":','"Code":"p0002","Code":');
  await assert.rejects(api.winReadEvidence(duplicate,sha(duplicate)));
  for(const change of [r=>r.OldFront.Divisions=null,r=>r.Front.Right+=100,r=>r.Link=null]){
    const altered=JSON.parse(real);change(altered.Rows[2]);assert.throws(()=>ok(altered));
  }
  // Two independent sources share a clause number. The chosen order and
  // displayed order can differ, and neither can affect each row's verdict.
  const project=JSON.parse(fs.readFileSync(path.join(__dirname,'design/project.json'),'utf8'));
  const [course,code]=project.sources;
  const long='A'.repeat(160);
  course.title=long;code.title=hostile;
  course.entries[0].ref=code.entries[0].ref='4.1.1';
  const evidence=async(confirmed=true)=>{
    const parsed=await api.winSpec(Buffer.from(JSON.stringify(project)));
    const selected=parsed.terms.filter(t=>t.verified).reverse();
    const assessed=api.winAssess(parsed,doc,sha(real),2,selected,confirmed);
    const before=JSON.stringify(assessed);
    const markup=api.winRuleEvidence(assessed,selected);
    assert.equal(JSON.stringify(assessed),before);
    assert(!/<img|<script|undefined|NaN/.test(markup));
    return markup;
  };
  const summary=await evidence();
  const [first,second]=summary.split('</li>');
  for(const s of ['>通过<','课设',long,'4.1.1','窗宽 = 1500 mm','优先级 5'])assert(first.includes(s),s);
  for(const s of ['>未通过<','工程','&lt;img','4.1.1','窗宽 ≥ 1600 mm','优先级 4','强制条件'])assert(second.includes(s),s);
  assert(!second.includes(long)&&!first.includes('&lt;img'));
  const pairs=summary.split('class="rule-conflicts"')[1];
  assert.match(pairs,/优先条件.*1\. 课设.*窗宽 = 1500 mm.*冲突条件.*2\. 工程.*窗宽 ≥ 1600 mm/);
  const pending=await evidence(false);
  assert(pending.includes('>待核<')&&!pending.includes('rule-conflicts'));
  code.level=5;code.title=long;
  const tied=await evidence();
  assert(tied.includes('course / test_course')&&tied.includes('engineering / test_engineering'));
  assert(tied.includes('同级冲突')&&!tied.includes('优先条件'));
  course.entries=Array.from({length:31},(_,i)=>{
    const e=JSON.parse(JSON.stringify(course.entries[0]));e.id='entry_'+i;e.rule.value=1100+i;
    return e;
  });
  const many=await evidence();
  assert(many.includes('草图取值冲突（496 组）')&&many.includes('<summary>其余 494 组冲突</summary>'));
  assert.equal((many.match(/同级冲突/g)||[]).length,992);
  console.log('PASS window viewer, byte pin, scope, source/condition evidence, conflicts, safe markup and local export');
})().catch(e=>{console.error(e);process.exitCode=1});
