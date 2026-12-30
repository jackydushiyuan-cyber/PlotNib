'use strict';
// Run production selection and model code against a minimal event environment.
// No CAD, no browser, no writes. Canvas painting is outside the test scope.
const vm=require('node:vm'),fs=require('node:fs'),path=require('node:path'),assert=require('node:assert/strict');
const root=path.resolve(__dirname,'../../web');
const read=name=>fs.readFileSync(path.join(root,name),'utf8').replace(/\r\n/g,'\n');
const sample=JSON.parse(read('lesson/view.json'));
const data=JSON.stringify(sample),pin='3'.repeat(64),noop=()=>{};
const elements=new Map();
class Node {
  constructor(kind){this.kind=kind;this.children=[];this.classList={toggle:noop,add:noop,remove:noop};
    this.value='';this.dataset={};this.attrs={};this.clientWidth=1000;this.clientHeight=600;}
  set id(v){elements.set(v,this);}
  setAttribute(k,v){this.attrs[k]=v}
  getAttribute(k){return this.attrs[k]}
  replaceChildren(...v){this.children=v}
  append(...v){this.children.push(...v)}
  prepend(...v){this.children.unshift(...v)}
  add(...v){this.append(...v)}
  addEventListener(){}
  scrollIntoView(){}
  focus(){}
  getContext(){return new Proxy({},{get:()=>noop})}
  replaceWith(other){this.other=other}
  querySelector(kind){return this.all().find(n=>n.kind===kind)}
  all(){return [this,...this.children.flatMap(n=>n.all())]}
  click(){return this.onclick({currentTarget:this})}
}
const by=k=>{if(!elements.has(k))elements.set(k,new Node(k));return elements.get(k)};
let views,packet;
const ctx={TextEncoder,TextDecoder,console,setTimeout:noop,clearTimeout:noop,matchMedia:()=>({matches:false}),
  window:{addEventListener:noop},document:{getElementById:by,querySelectorAll:()=>[],createElement:k=>new Node(k),addEventListener:noop},
  requestAnimationFrame:noop,cancelAnimationFrame:noop,ResizeObserver:class{observe(){} disconnect(){}},
  Option:Node,pictograms:{},walkthrough:false,showGuardedObjects:noop,drawRow:noop,
  mountHandoff:x=>packet=x.packet,editPanel:(a,b,c,d)=>{views=d;return {resetPreview:noop,hasData:()=>false,clear:noop,render:noop}}};
const api=vm.runInNewContext(['geometry','criteria','trial','set-model','set-check','view','set-canvas']
  .map(x=>read(x+'.js')).join('\n')+'\n'+read('set-app.js').split('\nSetReviewModel.load(')[0]+'\n;({SetReviewModel,DwgSetChecks,start});',ctx);
const indexed=raw=>({...api.SetReviewModel.indexed(raw,pin),raw,pin});
const plan='plan.dwg',front='front.dwg',seed='9A',selected=v=>[...views[v].selected];
const expand=()=>by('draft').children.filter(n=>n.className==='selectSimilar');
const editText=t=>{by('opinion').value=t;by('opinion').oninput()};
const sheet=(x,name=plan)=>x.drawings.find(d=>d.drawing.name===name).drawing;
function probe(){
  const base=JSON.parse(data),d=sheet(base);
  const seedRow=d.rows.find(r=>r.h===seed);
  d.layers.push({name:'Other',off:false},{name:'Off',off:true},{name:'Locked',off:false,locked:true});
  const rows=[
    {layer:'Other'}, {layer:'Off'}, {locked:true}, {partial:true}, {block:'C2'},
    {placement:null}, {layer:'Locked'}, {layer:'Locked'},
    {guard:'unverified',partial:true,locked:true,placement:null}
  ];
  rows.forEach((r,i)=>d.rows.push({...seedRow,h:'DE'+i,...r}));
  const m=indexed(base), same=Array.from(m.similar(plan,seed));
  for(const h of ['DE0','DE1','DE2','DE3','DE4','DE8'])assert(!same.includes(h));
  assert.equal(m.similar('absent',seed).length,0);
  assert.equal(m.similar(plan,'DE1').length,0);
  assert(!same.includes('DE5'));
  assert.equal(m.similar(plan,'DE6').length,0);
  for(const x of [{placement:null},{layer:'Locked'}]){
    const b=JSON.parse(data),drawing=sheet(b);
    drawing.layers.push({name:'Locked',off:false,locked:true});
    for(const h of ['DC0','DC1'])drawing.rows.push({...seedRow,h,...x});
    const n=indexed(b),ids=n.similar(plan,'DC0');
    if(ids.length)assert.throws(()=>n.trial([{number:1,op:'move',by:[1,1],sheet:plan,handle:'DC0'}],
      [{number:1,text:'test',targets:[n.target(plan,ids)]}]),/普通二维图元/);
  }
}
async function run(){
  probe();
  const m=indexed(sample), before=api.DwgSetChecks.inspect(sample);
  assert(before.every(r=>r.status==='ok'));
  const original=[...m.similar(plan,seed)];assert.equal(original.length,12);assert.notEqual(original[0],seed);
  const other=[...m.similar(front,'92')];assert.equal(other.length,30);
  await api.start(m);
  views[0].select([seed]);editText('保留输入');
  assert.equal(expand().length,1);expand()[0].click();
  assert.deepEqual(selected(0),original);assert.equal(by('opinion').value,'保留输入');
  assert.equal(by('saved').children.length,0);
  by('compare').click();views[1].select(['92']);expand()[1].click();
  assert.deepEqual(selected(1),other);expand()[0].click();
  assert.deepEqual(selected(0),[seed]);assert.deepEqual(selected(1),other);
  assert.equal(by('opinion').value,'保留输入');
  expand()[1].click();assert.deepEqual(selected(1),['92']);
  console.log('PASS dual drawing, original nonfirst seed, independent undo, note untouched');
  expand()[0].click();by('checksTab').click();by('runChecks').click();
  const check=by('runChecks').other.children.find(n=>n.dataset.check==='south');
  check.children.find(n=>n.textContent==='定位图元').click();
  const located=selected(0),actual=before.find(r=>r.key==='south').targets[0].handles;
  assert.deepEqual(located,Array.from(actual));
  views[0].select(['87'],true);assert.deepEqual(selected(0),located);
  by('notesTab').click();assert.deepEqual(selected(0),original);assert.deepEqual(selected(1),['92']);
  assert.equal(by('opinion').value,'保留输入');
  expand()[0].click();assert.deepEqual(selected(0),[seed]);
  assert.equal(by('addNote').click(),true);
  const saved=JSON.parse(packet()).comments;
  assert.deepEqual(saved[0].targets.map(t=>t.handles),[[seed],['92']]);
  console.log('PASS measured highlight and shift-pick not added to feedback, draft restored');
  await by('saved').all().find(n=>n.textContent==='编辑').click();
  expand()[1].click();assert.equal(by('addNote').click(),true);
  const revised=JSON.parse(packet()).comments;
  assert.deepEqual(revised[0].targets.map(t=>t.handles),[[seed],other]);
  assert.equal(expand().length,0);
  assert.equal(JSON.stringify(api.DwgSetChecks.inspect(sample)),JSON.stringify(before));
  assert.equal(JSON.stringify(sample),data);
  console.log('PASS commit + edit only explicitly expanded targets, nine checks and snapshot unchanged');
  const bulk=JSON.parse(data),d=sheet(bulk),one=d.rows.find(r=>r.h===seed);
  for(let i=0;i<117;i++)d.rows.push({...one,h:(0xDD000+i).toString(16).toUpperCase()});
  const big=indexed(bulk);assert.equal(big.similar(plan,seed).length,129);
  assert.throws(()=>big.target(plan,big.similar(plan,seed)),/128/);
  await api.start(big);views[0].select([seed]);expand()[0].click();
  assert.deepEqual(selected(0),[seed]);assert.match(by('toast').textContent,/128/);
  console.log('PASS 129 instances rejected without truncating or changing seed');
  await api.start(m);
  views[0].select([seed]);editText('首层草稿');expand()[0].click();
  by('checksTab').click();by('runChecks').click();
  const drains=by('runChecks').other.children.find(n=>n.dataset.check==='pipes');
  drains.children.find(n=>n.textContent==='定位图元').click();
  by('notesTab').click();
  assert.equal(views[0].data.name,plan);
  assert.deepEqual(selected(0),original);
  assert.equal(by('opinion').value,'首层草稿');
  expand()[0].click();
  assert.deepEqual(selected(0),[seed]);
  console.log('PASS review restores draft sheet and selection after measuring another pair');
}
run().catch(e=>{console.error(e);process.exitCode=1});
