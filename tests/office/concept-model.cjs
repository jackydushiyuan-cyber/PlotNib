// Node only. No files from a real project, web requests or CAD processes.
'use strict';
const assert=require('node:assert/strict'),fs=require('node:fs'),path=require('node:path'),vm=require('node:vm');
const source=fs.readFileSync(path.join(__dirname,'../../web/concept-model.js'),'utf8');
const load=()=>vm.runInNewContext(source+'\n;ConceptModel',{},{
  contextCodeGeneration:{strings:false,wasm:false}
});
const {validate,variants,task,apply,prompt}=load();
const plain=o=>JSON.parse(JSON.stringify(o));
const sha='f'.repeat(64),ref='12345678'.repeat(8);
const old={format:'plotnib/office-brief/1',windowWidth:1800,floorHeight:3600,lobbySetback:1500,
  sourceSha256:sha,entries:['Win_A','Win_2']};
const base={...old,format:'plotnib/office-brief/2',entry:0,canopy:2900,paired:false};
const numeric=['windowWidth','floorHeight','lobbySetback'];
const keys=[...numeric,'entry','canopy','paired'];
const noChange=new Set();
for(const src of [old,base]){
  const copy=validate(src);
  assert.deepEqual(plain(copy),base);
  copy.entries.push('other');
  assert.deepEqual(src.entries,['Win_A','Win_2']);
  for(const key of Object.keys(src)){
    const missing={...src};
    delete missing[key];
    assert.throws(()=>validate(missing));
  }
  for(const extra of [{name:'project'},{script:'x'},{format:'plotnib/office-brief/3'},
    {windowWidth:1701},{floorHeight:'3600'},{lobbySetback:NaN},{sourceSha256:null},{sourceSha256:sha.toUpperCase()},
    ...[Array(1),['a','a'],['1foo'],['a/b'],['constructor'],['prototype'],['x'.repeat(81)],
      Array.from({length:33},(_,i)=>'N'+i)].map(entries=>({entries}))]){
    assert.throws(()=>validate({...src,...extra}));
  }
}
assert.throws(()=>validate({...old,paired:true}));
for(const bad of [null,undefined,1,{},[],{...base,entry:2},{...base,entry:-0},{...base,entry:'-1'},
  {...base,paired:1},{...base,paired:'false'},{...base,canopy:3000},new Date()])assert.throws(()=>validate(bad));
assert.equal(validate({...old,sourceSha256:null,entries:[]}).sourceSha256,null);
const choices={entry:[-1,0,1],canopy:[2900,4200],paired:[true,false],
  windowWidth:[1500,1600,1700,1800,1900,2000,2100],floorHeight:[3360,3600,3840],
  lobbySetback:[900,1000,1100,1200,1300,1400,1500,1600,1700,1800]};
function enumerate(b,i=0){
  if(i===keys.length){
    assert.deepEqual(plain(validate(b)),b);
    noChange.add(JSON.stringify(b));
    return;
  }
  for(const value of choices[keys[i]])enumerate({...b,[keys[i]]:value},i+1);
}
enumerate(base);
assert.equal(noChange.size,2520);

// All 64 combinations of locked controls, including a fully fixed brief and
// one free binary choice. The solver always terminates without duplicate filler.
for(let bits=0;bits<64;bits++){
  const locks=keys.filter((k,i)=>bits&(1<<i));
  const n=keys.reduce((p,k)=>p*(locks.includes(k)?1:choices[k].length),1)-1;
  const result=variants(base,locks,'南入口',9);
  assert.equal(result.length,Math.min(9,n));
  assert.equal(new Set(result.map(b=>JSON.stringify(b))).size,result.length);
  assert.deepEqual(plain(result),plain(variants(old,[...locks].reverse(),'南入口',9)));
  for(const b of result){
    assert(noChange.has(JSON.stringify(b)));
    assert.notDeepEqual(plain(b),base);
    for(const k of locks)assert.equal(b[k],base[k]);
  }
}
const outputs=new Set();
for(let i=0;i<24;i++){
  const group=variants(old,[],String(i));
  assert.equal(group.length,3);
  assert.equal(new Set(group.map(b=>[Math.abs(b.entry),b.canopy,b.paired].join('/'))).size,3);
  outputs.add(JSON.stringify(group));
}
assert(outputs.size>1);
for(const locks of [null,{},['prototype'],['paired','paired'],['sourceSha256'],Array(1)]){
  assert.throws(()=>variants(base,locks,'s'));
  assert.throws(()=>task(base,locks));
}
for(const n of [NaN,0,1.2,25,'3'])assert.throws(()=>variants(base,[],'s',n));
for(const seed of [null,123,'A'.repeat(129)])assert.throws(()=>variants(base,[],seed));
const [a,b]=variants(old,numeric,'A');
a.entries.pop();
assert.deepEqual(plain(b.entries),base.entries);
assert.notEqual(prompt(old),prompt({...base,paired:true}));
for(const entry of choices.entry){
  const view=prompt({...base,entry,canopy:4200});
  assert(view.includes('第 '+(entry+4)+' 轴')&&view.includes('4200'));
}

const note='保持 A 的中间入口，采用 B 的宽雨棚与窗分组。';
const pin={x:.75,y:.4,text:'此处两窗一组。'};
const init=task(old,['entry','floorHeight'],note,[{...pin}],ref);
const good={...init.template,changes:{canopy:4200,paired:true},pending:['外墙材质另行确认']};
const expected={brief:{...base,canopy:4200,paired:true},pending:good.pending};
assert.deepEqual(plain(apply(init,good)),expected);
assert.deepEqual(plain(load().apply(plain(init),plain(good))),expected);
assert(!('entry' in init.options)&&!('floorHeight' in init.options));
assert.deepEqual(plain(init.options.canopy),[2900,4200]);
assert.equal(init.id,task(base,['floorHeight','entry'],note,[pin],ref).id);
assert.equal(init.id,task(Object.fromEntries(Object.entries(base).reverse()),init.locks,note,[pin],ref).id);
const onlyPending={...init.template,pending:['颜色无法写入此版图纸']};
assert.deepEqual(plain(apply(init,onlyPending)),{brief:base,pending:onlyPending.pending});
for(const delta of [{base:{...base,lobbySetback:900}},{base:{...base,entries:['Win_A']}},
  {base:{...base,sourceSha256:ref}},{locks:['entry']},{note:note+'。'},{pins:[{...pin,x:.2}]},
  {pins:[{...pin,text:'不同位置'}]},{ref:null},{ref:sha}]){
  const stale={...init,...delta};
  assert.throws(()=>apply(stale,good));
  const updated=task(stale.base,stale.locks,stale.note,stale.pins,stale.ref);
  assert.notEqual(init.id,updated.id);
  assert.throws(()=>apply(updated,good));
}
for(const changes of [{canopy:4100},{entry:-1},{entry:0},{paired:'true'},{paired:false},{format:old.format},
  {sourceSha256:ref},{entries:[]},{note:'hello'},{style:'red'},null,Array(1),
  JSON.parse('{"__proto__":{"paired":true}}'),Object.create({entry:-1})])
  assert.throws(()=>apply(init,{...good,changes}));
for(const answer of [init.template,null,[],{...good,id:'other'},{...good,format:'plotnib/1'},
  {...good,saveTo:'sheet.dwg'},{...good,pending:undefined},{...good,pending:['  ']},
  {...good,pending:['x'.repeat(301)]},{...good,pending:Array(1)},{...good,pending:Array(33).fill('x')}])
  assert.throws(()=>apply(init,answer));
for(const point of [{x:NaN},{x:1.1},{y:-.001},{text:''},{text:'💡'.repeat(151)},{file:'x.png'}])
  assert.throws(()=>task(base,[],note,[{...pin,...point}],ref));
assert.throws(()=>task(base,[],note,Array(33).fill(pin)));
assert.throws(()=>task(base,[],'x'.repeat(2001)));
assert.throws(()=>task(base,[],note,[],'D:/private.png'));
assert.equal(task(base,[],note,[{...pin,x:0,y:1}],null).pins.length,1);
assert.deepEqual(plain(init.base),base);
assert.deepEqual(plain(init.template.changes),{});
assert.deepEqual(plain(task(base,[]).options.canopy),[2900,4200]);
console.log('Concept model passed: 2520 variants, 64 lock sets, reproducible previews and checked AI proposals.');
