// node --test tests/decode-ui/test.cjs (Node 20+, offline; no SDK, CAD or DWG files).
'use strict';
const test=require('node:test'),assert=require('node:assert/strict');
const fs=require('node:fs'),path=require('node:path'),vm=require('node:vm');
const {webcrypto,createHash}=require('node:crypto'),{gzipSync}=require('node:zlib');
const source=name=>fs.readFileSync(path.join(__dirname,'../../web',name+'.js'),'utf8');
const workerCode=source('decode'),pageCode=['geometry','tasks','workspace'].map(source).join('\n');
const bytes=new TextEncoder().encode('AC1032'.padEnd(64,'\0')).buffer;
const sha=createHash('sha256').update(new Uint8Array(bytes)).digest('hex');
const snapshot={format:'dwg-context/1',layers:[],rows:[],name:'test',sha};
const line={type:'LINE',handle:'F',startPoint:{x:0,y:0},endPoint:{x:1,y:1}};
const db=(entities,...blocks)=>({tables:{BLOCK_RECORD:{entries:[{name:'*Model_Space',handle:'1',entities},...blocks]}}});

// Stub only the SDK boundary. Use the real projection, budgets and worker protocol.
async function decode(database,progress=true){
  let freed=0;
  const messages=[],self={};
  class LibreDwg{
    dwg_read_data(){return 42}
    convertEx(){return {database}}
    dwg_free(ptr){assert.equal(ptr,42);freed++}
  }
  vm.runInNewContext(workerCode,{self,console:{},LibreDwg,Dwg_File_Type:{DWG:1},
    createModule:async()=>({}),postMessage:m=>messages.push(m)});
  await self.onmessage({data:{bytes,progress}});
  assert.equal(freed,1);
  const end=messages.pop();
  assert.ok(messages.every(m=>m.progress&&!m.error&&!m.context));
  return {end,stages:messages.map(m=>m.progress),counts:messages.filter(m=>m.progress==='project').map(m=>[m.done,m.total])};
}
test('progress is opt-in; model wins over global counts; fallback keeps model ownership filters',async()=>{
  const database=db([line]);database.entities=Array(100001).fill(line);
  const plain=await decode(database,false);
  assert.deepEqual(plain.stages,[]);assert.equal(plain.end.context.rows.length,1);
  const result=await decode({...db([]),entities:[{isInPaperSpace:true},{type:'VIEWPORT'},
    {...line,ownerBlockRecordSoftId:'2'},{...line,ownerBlockRecordSoftId:'1'}]});
  assert.deepEqual(result.stages,['init','read','convert','preflight','project','send']);
  assert.deepEqual(result.counts,[[0,1]]);assert.equal(result.end.context.rows[0].h,'F');
});
test('100000 is allowed; accurate counts reject before layer traversal or projection',async()=>{
  const entities=Array(100000).fill({isVisible:false});
  const limit=await decode(db(entities));
  assert.ok(limit.end.context);assert.equal(limit.counts.length,20);
  assert.deepEqual(limit.counts.at(-1),[95000,100000]);
  entities.push(line);
  for(const database of [db(entities),{...db([]),entities}]){
    Object.defineProperty(database.tables,'LAYER',{get(){throw Error('too late')}});
    const {end,stages}=await decode(database);
    assert.equal(stages.at(-1),'preflight');assert.equal(end.code,'MODEL_LIMIT');
    assert.match(end.error,/100001.*10 万.*WBLOCK.*DWGCONTEXT/);
  }
  const database=db([line]);database.tables.LAYER={entries:Array(10001)};
  assert.equal((await decode(database)).end.code,'LAYER_LIMIT');
});
test('curved and closed polyline limits report the handle, nested owner and CAD recovery',async()=>{
  const insert={type:'INSERT',handle:'2',name:'B',insertionPoint:{x:0,y:0}};
  const curve={type:'LWPOLYLINE',handle:'75b',vertices:Array.from({length:3635},(_,x)=>({x,y:0,bulge:1}))};
  const {end,stages}=await decode(db([insert],{name:'B',entities:[curve]}));
  assert.equal(stages.at(-1),'project');assert.equal(end.code,'POLYLINE_LIMIT');
  assert.match(end.error,/#75B.*顶层 #2.*多段线过长.*3635.*200000.*WBLOCK.*DWGCONTEXT/);
  const closed={...curve,flag:512,vertices:Array(99999),handle:'<private>'};
  const failed=await decode(db([closed]));
  assert.equal(failed.end.code,'POLYLINE_LIMIT');assert.doesNotMatch(failed.end.error,/private/);
  assert.equal((await decode(db([insert],{name:'B',entities:[insert]}))).end.code,'DEPTH_LIMIT');
  const unknown=await decode({get tables(){throw RangeError('private')}});
  assert.doesNotMatch(unknown.end.error,/private/);assert.match(unknown.end.error,/DWGCONTEXT/);
});

function deferred(){
  let resolve;const promise=new Promise(r=>{resolve=r});return {promise,resolve};
}
const packed=gzipSync('test').toString('base64');
// Simulate DOM, file reads and events only. Hashing, inflation and validation are real.
function page({assets=packed+'.'+packed,crypto=webcrypto}={}){
  const loading={hidden:true,replaceChildren(...nodes){this.nodes=nodes}};
  const document={getElementById:()=>({textContent:assets}),createElement:()=>({setAttribute(k,v){this[k]=v}})};
  const posted=deferred(),reading=deferred(),workers=[],urls=new Set(),timers=new Set(),loaded=[],notes=[];
  class Worker{
    constructor(url){assert.ok(urls.has(url));workers.push(this)}
    postMessage(m){this.request=m;posted.resolve(this)}
    terminate(){this.terminated=true}
    message(data){this.onmessage({data})}
  }
  class FileReader{
    readAsArrayBuffer(){reading.resolve(this)}
    abort(){this.aborted=true;this.onabort()}
  }
  const env={AbortController,FileReader,Worker,document,Blob,Response,DecompressionStream,atob,crypto,TextDecoder,TextEncoder,
    URL:{createObjectURL(){const url='blob:'+workers.length;urls.add(url);return url},revokeObjectURL:url=>urls.delete(url)},
    setTimeout(fn,ms){assert.equal(ms,50000);timers.add(fn);return fn},clearTimeout:fn=>timers.delete(fn)};
  const Workspace=vm.runInNewContext(pageCode+'\n;Workspace',env);
  const app=Object.assign(Object.create(Workspace.prototype),{state:{},saveDraft(){},view:{dispose(){}},
    $:id=>{assert.equal(id,'loading');return loading},sheets(){},say:msg=>notes.push(msg),load:(...args)=>loaded.push(args)});
  function cleaned(){
    assert.equal(loading.hidden,true);assert.equal(loading.nodes.length,0);assert.equal(app.abort,null);
    assert.ok(workers.every(w=>w.terminated&&!w.onmessage&&!w.onerror&&!w.onmessageerror));
    assert.equal(urls.size,0);assert.equal(timers.size,0);
  }
  return {app,loading,loaded,notes,workers,timers,posted:posted.promise,reading:reading.promise,cleaned};
}
const file={name:'local.dwg',size:64,slice:(a,b)=>new Blob([bytes.slice(a,b)])};
const aborted={name:'AbortError'};
test('size, light build and invalid signature fail before reading the full file',async()=>{
  for(const [assets,change,error] of [[undefined,{size:67108865},/64 MiB/],['',{},/轻量版/],
    [undefined,{slice:(a,b)=>{assert.deepEqual([a,b],[0,6]);return new Blob(['notdwg'])}},/DWG 原文件/]]){
    const p=page({assets});
    await assert.rejects(p.app.open({...file,...change}),error);
    assert.equal(p.workers.length,0);assert.ok(p.loading.hidden);
  }
});
test('progress and unknown events never settle; file identity is local; success releases resources',async()=>{
  const p=page(),pending=p.app.open(file),reader=await p.reading;
  reader.result=bytes;reader.onload();
  const w=await p.posted,[status,cancel]=p.loading.nodes;
  assert.equal(status.role,'status');assert.equal(cancel.textContent,'取消读取');assert.equal(w.request.progress,true);
  for(const data of [null,{},'debug',{progress:'constructor'},{progress:'read',context:null},
    {progress:'project',done:5000,total:9000}])w.message(data);
  assert.match(status.textContent,/5000 \/ 9000/);assert.equal(p.timers.size,1);
  w.message({context:{...snapshot,sha:'0'.repeat(64),name:'not-local'}});
  await pending;p.cleaned();assert.equal(p.loaded.length,1);
  const [data,sourceBytes]=p.loaded[0];assert.equal(data.name,file.name);assert.equal(data.sha,sha);assert.equal(sourceBytes,bytes);
});
test('user cancellation covers file reading, hashing, worker and late replies',async()=>{
  const p=page(),first=p.app.open(file),reader=await p.reading;
  p.loading.nodes[1].onclick();await assert.rejects(first,aborted);assert.ok(reader.aborted);p.cleaned();
  const hash=deferred(),slow=page({crypto:{subtle:{digest:()=>hash.promise}}});
  const pending=slow.app.decode(bytes,file.name);slow.loading.nodes[1].onclick();
  await assert.rejects(pending,aborted);hash.resolve(bytes);slow.cleaned();assert.equal(slow.workers.length,0);
  const running=p.app.run(()=>p.app.decode(bytes,file.name)),w=await p.posted,late=w.onmessage;
  p.loading.nodes[1].onclick();late({data:{context:snapshot}});await running;
  p.cleaned();assert.equal(p.loaded.length,0);assert.deepEqual(p.notes,['已取消读取。','已取消读取。']);
});
test('stale reads cannot replace a newer request, hide its overlay, or act after dispose',async()=>{
  const first=deferred(),p=page(),old=p.app.open({...file,slice:()=>({arrayBuffer:()=>first.promise})});
  const stale=p.loading.nodes[1],next=p.app.decode(bytes,'new.dwg'),w=await p.posted;
  stale.onclick();first.resolve(bytes.slice(0,6));await assert.rejects(old,aborted);
  assert.equal(p.loading.hidden,false);assert.equal(p.loaded.length,0);
  w.message({context:snapshot});await next;p.cleaned();assert.equal(p.loaded[0][0].name,'new.dwg');
  const q=page(),pending=q.app.decode(bytes,file.name);await q.posted;
  q.app.sheets=()=>assert.fail('refresh after disposal');q.app.dispose();await assert.rejects(pending,aborted);q.cleaned();
});
test('opening JSON cancels a worker; late JSON cannot overwrite a newer snapshot',async()=>{
  const p=page(),pending=p.app.decode(bytes,file.name);await p.posted;
  const json={name:'view.json',size:300,text:async()=>JSON.stringify(snapshot)};
  const text=deferred(),old=p.app.open({...json,text:()=>text.promise});
  await assert.rejects(pending,aborted);await p.app.open(json);
  text.resolve('{');await assert.rejects(old,aborted);assert.equal(p.loaded.length,1);p.cleaned();
  p.app.load=()=>{throw Error('load failed')};await assert.rejects(p.app.open(json),/load failed/);
});
test('fixed timeout, malformed output, worker failure and digest mismatch never load a drawing',async()=>{
  for(const [action,error] of [
    [(w,p)=>{const [deadline]=p.timers;w.message({progress:'read'});assert.ok(p.timers.has(deadline));deadline()},/超时.*DWGCONTEXT/],
    [w=>w.message({error:'#75B 多段线过长'}),/#75B/],
    [w=>w.onmessageerror(),/DWGCONTEXT/],
    [w=>w.onerror({preventDefault(){}}),/DWGCONTEXT/],
    [w=>w.message({context:{...snapshot,rows:[{h:'invalid'}]}}),/有效的 CAD/],
    [w=>w.message({context:snapshot}),/原图校验失败/]
  ]){
    const p=page(),pending=p.app.decode(bytes,file.name,null,0,null,'0'.repeat(64));
    action(await p.posted,p);await assert.rejects(pending,error);p.cleaned();assert.equal(p.loaded.length,0);
  }
});
