'use strict';
// Exercise the two warning surfaces with synthetic snapshots. No CAD or browser.
const vm=require('node:vm'),fs=require('node:fs'),path=require('node:path'),assert=require('node:assert/strict');
const read=name=>fs.readFileSync(path.resolve(__dirname,'../../web',name+'.js'),'utf8').replace(/\r\n/g,'\n');
const noop=()=>{},elements=new Map(),pin='a'.repeat(64);
class Element {
  constructor(kind){this.kind=kind;this.children=[];this.classList={toggle:noop,add:noop,remove:noop};
    this.value='';this.dataset={};this.attrs={};this.clientWidth=1000;this.clientHeight=600}
  set id(v){elements.set(v,this)}
  setAttribute(k,v){this.attrs[k]=v}
  getAttribute(k){return this.attrs[k]}
  replaceChildren(...v){this.children=v}
  append(...v){this.children.push(...v)}
  prepend(...v){this.children.unshift(...v)}
  add(...v){this.append(...v)}
  addEventListener(){}
  scrollIntoView(){this.scrolled=true}
  getContext(){return new Proxy({},{get:()=>noop})}
  all(){return [this,...this.children.flatMap(n=>n.all())]}
  click(){return this.onclick({currentTarget:this})}
}
const by=k=>{if(!elements.has(k))elements.set(k,new Element(k));return elements.get(k)};
const ctx={TextEncoder,TextDecoder,console,setTimeout:noop,clearTimeout:noop,matchMedia:()=>({matches:false}),
  window:{addEventListener:noop},document:{getElementById:by,querySelectorAll:()=>[],createElement:k=>new Element(k),addEventListener:noop},
  requestAnimationFrame:noop,cancelAnimationFrame:noop,ResizeObserver:class{observe(){} disconnect(){}},
  Option:Element,pictograms:{},walkthrough:false,mountHandoff:noop,
  editPanel:()=>({resetPreview:noop,hasData:()=>false,clear:noop,render:noop})};
const edits=read('set-edits');
const api=vm.runInNewContext(['geometry','criteria','trial','set-model','view','set-canvas'].map(read).join('\n')+
  '\n'+edits.slice(edits.indexOf('function showGuardedObjects('))+'\n'+read('set-app').split('\nSetReviewModel.load(')[0]+
  '\n;({SetReviewModel,start,guardSummary,Workspace:(()=>{'+read('workspace')+'\nreturn Workspace})()});',ctx);
function single(doc,compatible=false){
  const workspace={$:by,cfg:{compatible:compatible?{[doc.sha]:{}}:null},drafts:new Map(),saveDraft:noop,draftKey:noop,
    overlay:noop,clearPlan:noop,sheets:noop,view:{load:noop,selected:new Set()},mode:noop,tab:noop,selection:noop,meta:noop,button:by,bundle:noop};
  api.Workspace.prototype.load.call(workspace,doc);
  return by('notice').innerHTML;
}
const parts=[[0,1,1,2,2]],guarded=guard=>({guard,locked:true,partial:true,parts:[]});
const copies=(n,code)=>Array.from({length:n},()=>guarded('proxy:'+code));
const sheet=(name,rows)=>({version:1,drawing:{name:name+'.dwg',format:'dwg-context/1',sha:pin,unit:'Millimeters',
  layers:[{name:'0'}],rows:rows.map((r,i)=>({h:(i+1).toString(16),layer:'0',type:'LINE',parts,...r}))}});
const plans=[...copies(4,'TCH_WALL'),...copies(7,'TCH_OPENING')],sections=[...copies(6,'TCH_DIMENSION2'),...copies(10,'TCH_ELEVATION')];
const raw={format:'plotnib/set-view/1',project:pin,code:'p0001',drawings:[
  sheet('A',[{},...plans,guarded('proxy:TCH_SYMB_SECTION')]),sheet('B',[{},...plans]),
  sheet('C',[{},...sections]),sheet('D',[{},...sections])]};
const indexed=raw=>({...api.SetReviewModel.indexed(raw,pin),raw,pin});
const warnings=()=>by('surfaces').all().filter(n=>n.className==='notice guarded');
(async()=>{
  const before=JSON.stringify(raw),model=indexed(raw);
  assert.deepEqual([...model.sheets.values()].map(s=>s.guards.missing),[12,11,16,16]);
  for(const s of model.sheets.values()){
    assert.ok(s.trialBlocked);assert.equal(s.visible(s.rows.get('2')),false);
    const notice=single(s.doc,true);
    assert.ok(notice.includes(s.guards.headline));assert.match(notice,/专业 CAD.*DWGTASK.*DWGSETVIEW.*兼容 DWG/);
  }
  await api.start(model);
  assert.equal(by('surfaces').all().some(n=>n.className==='missingDrawing'),false);
  assert.match(warnings()[0].textContent,/未显示的专业对象：12（洞口 7、墙 4、剖切符号 1）\s*请回专业 CAD/);
  assert.match(by('files').children[2].getAttribute('aria-label'),/仅会审.*16（标高 10、标注 6）/);
  by('compare').click();assert.equal(warnings().length,2);
  assert.match(warnings()[1].textContent,/未显示的专业对象：11（洞口 7、墙 4）/);
  warnings()[1].click();assert.ok(by('guards').open);
  assert.match(by('guards').children.find(n=>n.scrolled).textContent,/^B\.dwg/);
  const list=by('guards').all().map(n=>n.textContent).join('\n');
  assert.match(list,/未显示的专业对象：55/);assert.match(list,/#2　代理 TCH_WALL · 无轮廓/);
  assert.equal(JSON.stringify(raw),before);
  console.log('PASS per-sheet banners, dual view, matching protected list, read-only snapshot and compatible DWG');

  const rows=[guarded('native:TCH_WALL'),guarded('nested-proxy:TCH_WALL'),guarded('nested-native:CUSTOM'),
    guarded('proxy:UNKNOWN'),guarded('unverified'),{...guarded('proxy:TCH_OPENING'),parts},{partial:true,parts:[]}];
  const {guards,doc}=indexed({...raw,drawings:[sheet('X',rows)]}).sheets.get('X.dwg');
  assert.deepEqual([guards.partial,guards.rows.length,guards.empty,guards.missing],[7,6,5,4]);
  assert.match(guards.headline,/墙 2、CUSTOM 1、类型未知 1.*2 个按块计/);
  assert.doesNotMatch(guards.headline,/洞口/);
  assert.match(single(doc),/未显示的专业对象：4.*有 7 个对象未完整显示.*受保护 6 个，含 5 个/);
  const heuristic={...doc,rows:doc.rows.slice(4),native:true,issue:true,incomplete:10};
  assert.match(single(heuristic),/可能含天正对象.*10 个对象未完整显示.*解析器提示/);
  assert.doesNotMatch(single(heuristic),/未显示的专业对象/);
  assert.throws(()=>indexed({...raw,drawings:[sheet('X',[guarded('proxy:<script>')])]}),/保护状态/);
  assert.equal(single({...doc,rows:[],sha:'NEW'}),'');assert.ok(by('notice').hidden);
  console.log('PASS native, nested, unknown, unverified, visible partial, generic warnings and malformed guard');

  elements.clear();await api.start(indexed({...raw,drawings:[sheet('E',copies(31,'TCH_WALL'))]}));
  assert.ok(by('surfaces').all().some(n=>n.className==='missingDrawing'));
  const entries=()=>by('guards').all().filter(n=>n.textContent?.startsWith('#'));
  assert.equal(entries().length,30);by('guards').children.find(n=>n.textContent==='显示更多').click();assert.equal(entries().length,31);
  const large=api.guardSummary({rows:Array.from({length:100000},(_,i)=>guarded('proxy:'+'X'.repeat(50)+i))});
  assert.equal(large.missing,100000);assert.match(large.headline,/其他 99996/);assert.ok(large.headline.length<130);
  console.log('PASS blank drawing message, paginated handles and bounded 100k-row warning');
})().catch(e=>{console.error(e);process.exitCode=1});
