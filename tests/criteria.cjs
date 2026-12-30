// Exercise the same pure functions as the offline page. All conditions and
// windows in these fixtures are fictitious. No network, browser, CAD or SDK.
'use strict';
const assert=require('node:assert/strict'),crypto=require('node:crypto'),fs=require('node:fs');
const os=require('node:os'),path=require('node:path'),vm=require('node:vm');
const {spawnSync}=require('node:child_process');
const args=process.argv.slice(2);
assert(!args.length||args.length===2&&args[0]==='--python','Usage: node tests/criteria.cjs [--python interpreter]');
const python=args[1]||'python';
const web=name=>fs.readFileSync(path.join(__dirname,'../web',name),'utf8');
const py=path.resolve(__dirname,'../tools/design-review/review.py');
const original=path.join(__dirname,'design/project.json'),sample=path.join(__dirname,'bridge/demo.json');
const bytes=fs.readFileSync(original),raw=fs.readFileSync(sample);
const hash=buf=>crypto.createHash('sha256').update(buf).digest('hex');
const digest=hash(raw),doc=JSON.parse(raw);
const encode=value=>Buffer.from(JSON.stringify(value),'utf8');
const plain=v=>JSON.parse(JSON.stringify(v));
const sandbox={crypto:crypto.webcrypto,TextDecoder};
const api=vm.runInNewContext('"use strict";\n'+web('geometry.js')+'\n'+web('tasks.js')+'\n'+web('criteria.js')+
  '\n;({winSpec,winAssess,winCriteria})',sandbox,{contextCodeGeneration:{strings:false,wasm:false}});
const {winSpec,winAssess}=api;
let comparisons=0;

function compare(folder,p,d,state,expectedCode){
  const project=path.join(folder,'project.json'),report=path.join(folder,'report.json'),scope=path.join(folder,'scope.json');
  fs.writeFileSync(project,p);fs.writeFileSync(report,d);fs.writeFileSync(scope,encode(state.scope));
  const output=spawnSync(python,['-I','-B','-X','utf8',py,'--project',project,'--report',report,'check','--scope',scope],
    {encoding:'utf8',windowsHide:true,timeout:15000,shell:false});
  if(output.error)throw output.error;
  assert.equal(output.status,expectedCode,output.stderr||output.stdout);
  assert.equal(output.stderr,'');
  const result=JSON.parse(output.stdout);
  assert.equal(result.ReadOnly,true);
  assert.deepEqual(result.Spec,plain(state.scope.Spec));
  if(expectedCode===3){
    assert.equal(result.State,'stale');
    assert.equal(result.Design.length,0);
    assert.equal(result.Cad.ReportSha256,hash(d));
    assert.deepEqual(result.Issues,['cad_changed']);
    return;
  }
  assert.deepEqual(result.Cad,plain(state.scope.Cad));
  assert.equal(result.Selected,1);
  assert.equal(result.Course.Status,state.course);
  assert.equal(result.Code.Status,state.engineering);
  assert.deepEqual(result.Course.Rows,plain(state.courseRows));
  assert.deepEqual(result.Code.Rows,plain(state.engineeringRows));
  assert.deepEqual(result.Design[0].Draft,plain(state.draft));
  assert.equal(result.Design[0].Row,state.scope.Windows[0].Row);
  comparisons++;
}

async function run(folder){
  assert.deepEqual(plain(api.winCriteria.parseJson(raw.toString('utf8'))), doc);
  assert.equal(api.winCriteria.report(doc,digest).cad.ReportSha256,digest);
  assert.throws(()=>api.winCriteria.parseJson('{"foo":1,"\\u0066oo":2}'));
  const parsed=await winSpec(bytes);
  // These APIs may be absent in older browser engines. Exercise strict
  // validation in a separate realm without weakening the native JSON guard.
  const legacy=vm.runInNewContext('"use strict";Object.hasOwn=undefined;Array.prototype.at=undefined;\n'+
    web('criteria.js')+'\n;({winSpec,winAssess,winCriteria})',{crypto:crypto.webcrypto,TextDecoder},
    {contextCodeGeneration:{strings:false,wasm:false}});
  const legacyDoc=legacy.winCriteria.parseJson(raw.toString('utf8'));
  assert.equal(legacy.winAssess(await legacy.winSpec(bytes),legacyDoc,digest,2,['test_course'],true).course,'pass');
  assert.throws(()=>legacy.winCriteria.parseJson('{"name":1,"\\u006eame":2}'));
  const other=await winSpec(Uint8Array.from(bytes).buffer);
  assert.equal(parsed.spec.ProjectSha256,hash(bytes));
  assert.deepEqual(plain(other.spec),plain(parsed.spec));
  assert.equal(parsed.terms.length,3);
  const keys=parsed.terms.map(t=>t.entry);
  assert.deepEqual(plain(keys),['test_candidate','test_course','test_engineering']);
  assert.equal(parsed.terms[0].verified,false);
  assert.equal(parsed.terms[1].priority,5);
  assert.equal(parsed.terms[2].mandatory,true);
  assert.equal(parsed.terms[2].condition,'窗宽 ≥ 1600 mm');
  assert.equal(parsed.terms[2].track,'code');
  const use=(index=2,terms=keys,confirmed=true)=>winAssess(parsed,doc,digest,index,terms,confirmed);
  for(let i=0;i<3;i++)compare(folder,bytes,raw,use(i),i===2?4:5);
  compare(folder,bytes,raw,use(2,parsed.terms,false),5);
  compare(folder,bytes,raw,use(2,['test_course']),0);
  compare(folder,bytes,raw,use(2,['test_candidate']),5);
  const main=use(),preview=use(2,[],false);
  assert.equal(preview.scope,null);
  assert.equal(preview.course,'not_assessed');
  assert.equal(preview.engineering,'not_assessed');
  assert.equal(main.draft.Min,1500);
  assert.equal(main.draft.Conflicts[0].Lower,'test_engineering');
  assert.equal(main.course,'pass');
  assert.equal(main.engineering,'fail');
  assert.equal(main.scope.Windows[0].Row,3);
  assert.equal(use(1).scope.Windows[0].SourceHeadId,'d'.repeat(64));
  assert(use(1).reason.includes('分格未知'));
  assert(use(0).reason.includes('版本'));
  assert.equal(use(2,[{...parsed.terms[0],verified:true,mandatory:true}]).engineering,'pending');
  assert.throws(()=>{parsed.terms[0].verified=true});
  assert.throws(()=>{parsed.spec.Revision='other'});
  const active=use();
  active.scope.Cad.Sheets.S1='0'.repeat(64);
  assert.equal(use().scope.Cad.Sheets.S1,doc.Sheets[0].Value);
  const baseline=JSON.parse(fs.readFileSync(path.join(__dirname,'design/scope.json')));
  assert.deepEqual(plain(main.scope),{...baseline,Windows:[baseline.Windows[2]]});

  const mod=async(change,expectedCode,selected=keys)=>{
    const d=plain(doc),p=JSON.parse(bytes);
    change(p,d);
    const pRaw=encode(p),dRaw=encode(d);
    const t=winAssess(await winSpec(pRaw),d,hash(dRaw),2,selected,true);
    compare(folder,pRaw,dRaw,t,expectedCode);
    return t;
  };
  // Resolve sheet IDs by exact spelling only. A shared handle across two
  // sheets must keep the right SHA even if other runtimes fold the names.
  for(const [p,f] of [['ß','SS'],['σ','ς'],['ı','I'],['ſ','S'],['\u019b','\ua7dc'],['\u10d0','\u1c90'],
                        ['\u{10428}','\u{10400}'],['é','e\u0301'],['\u{10428}'.repeat(88),'\u{10400}'.repeat(88)]]){
    const renamed=(d)=>{
      const [plan,front]=[p+'.dwg',f+'.dwg'];
      d.Sheets[0].Key=plan;d.Sheets[1].Key=front;
      for(const r of d.Rows){r.PlanName=plan;r.FrontName=front;}
    };
    const state=await mod((_,d)=>renamed(d),4);
    const row=state.scope.Windows[0];
    assert.equal(row.Plan.Sheet,'S1');assert.equal(row.Front.Sheet,'S2');
    assert.deepEqual(plain(state.scope.Cad.Sheets),{S1:'1'.repeat(64),S2:'2'.repeat(64)});
    const changed=plain(doc);renamed(changed);
    changed.Rows[0].PlanName=p+'.DWG';
    assert.throws(()=>api.winCriteria.report(changed,digest));
    renamed(changed);changed.Sheets.push({Key:p+'.DWG',Value:'3'.repeat(64)});
    assert.throws(()=>api.winCriteria.report(changed,digest));
  }
  for(const name of ['\u{10400}'.repeat(89)+'.dwg','示\u202e例.dwg','x\u2066.dwg','\ufeffx.dwg']){
    const d=plain(doc);d.Sheets.push({Key:name,Value:'3'.repeat(64)});
    assert.throws(()=>api.winCriteria.report(d,digest));
  }
  const tie=await mod(p=>{p.sources[1].level=5},4);
  assert.equal(tie.draft.Status,'tie');
  assert.equal(tie.draft.Max,null);
  assert.equal(tie.course,'pass');
  const agreed=await mod(p=>{p.sources[1].entries[0].rule.value=1400},0,['test_course','test_engineering']);
  assert.equal(agreed.engineering,'pass');
  await mod((_,d)=>d.Warnings.push('requires review'),5);
  await mod((_,d)=>Object.assign(d.Rows[2],{Stale:true,Status:'recheck'}),5);
  await mod((_,d)=>Object.assign(d.Rows[2],{Front:null,Status:'missing'}),5);
  await mod((_,d)=>{
    const r=d.Rows[2];r.Plan.Divisions=null;r.Status='boundary';
  },5);
  await mod((p,d)=>{
    for(const q of ['Plan','Front','OldPlan','OldFront'])Object.assign(d.Rows[2][q],{Left:.1,Right:1500.105});
    p.sources[0].entries[0].rule.value=1500.005;
  },0,['test_course']);
  await mod((p,d)=>{
    d.Rows[2].Front.Right+=.005;d.Rows[2].OldFront.Right+=.005;
  },4,['test_course']);
  const drift=await mod((_,d)=>{d.Rows[2].Front.Right+=100;d.Rows[2].Status='drift'},5);
  assert(drift.courseRows[0].Reasons.includes('window_drift'));
  for(const [left,right] of [[.009,1500.018],[.009,1499.991]]){
    await mod((_,d)=>{
      const r=d.Rows[2];
      for(const key of ['Plan','OldPlan'])Object.assign(r[key],{Left:0,Right:1500});
      for(const key of ['Front','OldFront'])Object.assign(r[key],{Left:left,Right:right});
      assert.throws(()=>api.winCriteria.report(d,digest));
      r.Status='drift';
    },5);
  }
  await mod((_,d)=>{
    const r=d.Rows[2];
    for(const [k,sign] of [['Plan',1],['Front',-1]]){
      r[k].Left+=sign*.009;r[k].Right+=sign*.018;
    }
    r.Status='conflict';
  },5);
  for(const status of ['drift','boundary','recheck','conflict']){
    await mod((_,d)=>{
      const r=d.Rows[2];
      r.OldPlan.Divisions=null;
      r.Plan.Divisions=[.3];r.Front.Divisions=[.7];r.Status='boundary';
      assert.throws(()=>api.winCriteria.report(d,digest));
      if(status==='boundary'||status==='recheck')r.Front.Divisions=[.3];
      if(status==='recheck')r.Stale=true;
      if(status==='conflict'){r.Plan.Right+=50;r.Front.Right+=70}
      r.Status=status;
    },5);
  }
  const unsourced=await mod(p=>{p.sources[0].enabled=false},5,['test_course']);
  assert(unsourced.courseRows[0].Reasons.includes('source_disabled'));
  await mod(p=>{p.sources[0].entries[0].verified=false},5,['test_course']);
  await mod(p=>{p.sources[0].status='pending'},5,['test_course']);
  const verified=await mod(p=>{p.sources[2].status='verified';p.sources[2].entries[0].verified=true},4,['test_candidate']);
  assert.equal(verified.engineering,'fail');
  const unknown=await mod(p=>{p.sources[0].kind='其他'},5,['test_course']);
  assert(unknown.engineeringRows[0].Reasons.includes('track_unspecified'));

  const unpaired=plain(doc);
  unpaired.Mode='suggestions';unpaired.LinkHead='';
  unpaired.Rows=[{...doc.Rows[2],Plan:null,PlanHandle:null,PlanAxis:null,OldPlan:null,OldFront:null,Status:'unmatched',Link:null}];
  compare(folder,bytes,encode(unpaired),winAssess(parsed,unpaired,hash(encode(unpaired)),0,keys,true),5);
  const exact=plain(unpaired);
  exact.Rows=[{...doc.Rows[2],Status:'exact',Link:null,OldPlan:null,OldFront:null}];
  compare(folder,bytes,encode(exact),winAssess(parsed,exact,hash(encode(exact)),0,keys,true),5);
  for(const [left,right] of [[.009,1500.018],[.009,1499.991],[-200,1700]]){
    const preview=plain(exact),r=preview.Rows[0];
    Object.assign(r.Plan,{Left:0,Right:1500});
    Object.assign(r.Front,{Left:left,Right:right});
    assert.throws(()=>api.winCriteria.report(preview,digest));
    r.Status='review';
    const data=encode(preview);
    compare(folder,bytes,data,winAssess(parsed,preview,hash(data),0,keys,true),5);
    r.Plan.Divisions=null;
    api.winCriteria.report(preview,digest);
    r.Status='boundary';
    assert.throws(()=>api.winCriteria.report(preview,digest));
  }
  const untrusted='private_tag <img src=x onerror="globalThis.executed=true">';
  const injected=await mod((p,d)=>{
    p.sources[0].title=untrusted;p.sources[0].entries[0].text=untrusted;
    d.Rows[2].PlanLabel=untrusted;d.Rows[2].Reason=untrusted;
  },4);
  assert(!JSON.stringify(injected).includes('private_tag'));
  assert(!JSON.stringify(injected).includes('plan.dwg'));
  assert.equal(sandbox.executed,undefined);

  for(const data of [Buffer.from('{'),Buffer.from([0xff]),Buffer.from('[]'),Buffer.alloc(24*1024*1024+1),
      Buffer.from('['.repeat(33)+']'.repeat(33)),Buffer.from(bytes.toString().replace('{','{"\\u0069d":"other",')),
      Buffer.from(bytes.toString().replace('888','1e400')),Buffer.from(bytes.toString().replace('888','9'.repeat(21)))])
    await assert.rejects(winSpec(data));
  for(const [where,key,value] of [['source','level',false],['source','status','ready'],['source','id','constructor'],
    ['source','enabled',1],['entry','level',6],['entry','id','test_candidate'],['entry','verified',1],
    ['entry','origin','builtin'],['rule','mandatory',null],['rule','value',0],['rule','value',1e-7],['rule','unit','m'],
    ['rule','op','eval'],['rule','command','rewrite'],['rule','label','ambiguous']]){
    const p=JSON.parse(bytes),source=p.sources[0],entry=source.entries[0],rule=entry.rule;
    ({source,entry,rule})[where][key]=value;
    await assert.rejects(winSpec(encode(p)));
  }
  for(const selected of [[keys[0],keys[0]],new Array(33).fill(keys[0]),['missing'],[{source:'unknown',entry:keys[0]}],1])
    assert.throws(()=>use(2,selected,true));
  for(const index of [-1,3,true,.5])assert.throws(()=>use(index));
  assert.throws(()=>use(2,keys,1));
  assert.throws(()=>winAssess(plain(parsed),doc,digest,2,keys,true));
  assert.throws(()=>winAssess(parsed,doc,'invalid',2,keys,true));
  for(const change of [
    d=>d.ReadOnly=false,d=>d.ProjectId='unknown',d=>d.LinkHead='',d=>d.Sheets[0].Key='private/plan.dwg',
    d=>d.Sheets[0].Value='invalid',d=>d.Rows[2].Status='exact',d=>d.Rows[2].PlanHandle='00A',
    d=>d.Rows[2].Plan.Divisions=[.5,.1],d=>d.Rows[2].Plan.Right+=1,d=>d.Rows[2].PlanAxis.X=NaN,
    d=>d.Rows[2].Stale=true,d=>d.Rows[2].Front.Divisions=null,d=>d.Rows[2].SourceHeadId='e'.repeat(64),
    d=>d.Rows[2].Link=d.Rows[0].Link,d=>d.Rows[2].PlanHandle=d.Rows[0].PlanHandle,d=>d.Rows[2].write=true
  ]){
    const d=plain(doc);change(d);
    assert.throws(()=>winAssess(parsed,d,digest,2,keys,true));
  }
  // A stale scope may never be applied to different saved bytes.
  const stale=plain(main);stale.scope.Cad.ReportSha256='f'.repeat(64);
  compare(folder,bytes,raw,stale,3);
}

const dir=fs.mkdtempSync(path.join(os.tmpdir(),'dwg-criteria-'));
run(dir).then(()=>console.log('PASS offline window criteria, '+comparisons+' CLI comparisons, privacy and malformed inputs'))
  .catch(err=>{console.error(err);process.exitCode=1})
  .finally(()=>{
    for(const name of ['project.json','report.json','scope.json']){
      const file=path.join(dir,name);
      if(fs.existsSync(file))fs.unlinkSync(file);
    }
    fs.rmdirSync(dir);
  });
