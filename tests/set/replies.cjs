// Offline Playwright test for an anonymous five-sheet DWGSETVIEW teaching export.
// The input is read only. Every run has a fresh directory under the supplied parent.
'use strict';
const {chromium}=require('playwright');
const assert=require('node:assert/strict');
const {createHash}=require('node:crypto');
const fs=require('node:fs'),path=require('node:path'),{pathToFileURL}=require('node:url');
const [input,parent,...extra]=process.argv.slice(2);
if(!input || !parent || extra.length) throw Error('node tests/set/replies.cjs <Set.html> <existing output parent>');
assert(fs.statSync(input).isFile() && /\.html?$/i.test(input));
assert(fs.statSync(parent).isDirectory());
const dir=fs.mkdtempSync(path.join(path.resolve(parent),'set-replies-'));
const file=name=>path.join(dir,name),url=pathToFileURL(path.resolve(input)).href;
const hash=b=>createHash('sha256').update(b).digest('hex');
const bytes=v=>Buffer.isBuffer(v)?v:Buffer.from(JSON.stringify(v));
const html=fs.readFileSync(input),source=html.toString('utf8');
const embedded=source.match(/<script type="application\/json" id="set-snapshot">([\s\S]*?)<\/script>/)?.[1];
assert(embedded && embedded!=='null','Supply an anonymous five-sheet export, not a blank template.');
const snapshot=hash(embedded),view=JSON.parse(embedded);
assert.equal(snapshot,source.match(/<meta name="set-sha256" content="([a-f0-9]{64})">/)?.[1]);
assert.equal(view.format,'plotnib/set-view/1');
assert.deepEqual(view.drawings.map(r=>r.drawing.name).sort(),['front.dwg','plan.dwg','roof.dwg','section.dwg','stair.dwg']);
const report={snapshot,errors:[],network:[],rejected:[],downloads:{},checks:[]};
const card=(p,n)=>p.locator('#saved .savedNote').nth(n-1);
const reply=(p,n,client)=>card(p,n).locator('.assistantReply[data-client="'+client+'"]');
const item=(number,kind,text)=>({number,kind,text});
const batch=(raw,client,...replies)=>({format:'plotnib/set-reply/1',snapshot,commentsSha256:hash(raw),client,replies});
const other=h=>(h[0]==='0'?'1':'0')+h.slice(1);
const shot=(p,name)=>p.screenshot({path:file(name+'.png'),animations:'disabled'});

async function open(browser,width=1366,height=850){
  const ctx=await browser.newContext({viewport:{width,height},offline:true,serviceWorkers:'block',acceptDownloads:true});
  const allowed=u=>u===url || /^(blob|data):/.test(u);
  ctx.on('request',r=>{if(!allowed(r.url()))report.network.push(new URL(r.url()).protocol)});
  await ctx.route('**/*',r=>allowed(r.request().url())?r.continue():r.abort());
  const p=await ctx.newPage();
  p.setDefaultTimeout(6000);
  p.on('pageerror',e=>report.errors.push(e.name));
  p.on('console',m=>{if(['warning','error'].includes(m.type()))report.errors.push(m.type())});
  p.on('dialog',d=>{report.errors.push(d.type());d.dismiss().catch(()=>{})});
  await p.goto(url);
  await p.locator('#work').waitFor();
  assert.equal(p.url(),url);
  assert((await p.title()).includes(view.code));
  assert.match(await p.locator('#import').textContent(),/导入意见或回复/);
  assert.equal(await p.locator('vite-error-overlay,nextjs-portal,[data-nextjs-dialog-overlay]').count(),0);
  assert.equal(await p.locator('#files .sheet').count(),5);
  assert.equal(await p.locator('.savedNote,.assistantReply').count(),0);
  return p;
}

async function save(p,name){
  const [d]=await Promise.all([p.waitForEvent('download'),p.locator('#export').click()]);
  const output=file(name+'.json');
  await d.saveAs(output);
  assert.equal(await d.failure(),null);
  const raw=fs.readFileSync(output);
  report.downloads[name]={bytes:raw.length,sha256:hash(raw)};
  return raw;
}

async function author(p){
  await p.locator('#checksTab').press('Enter');
  await p.locator('#runChecks').press('Space');
  assert.equal(await p.locator('.issue.ok').count(),9);
  for(const k of ['south','levels','hatch']){
    await p.locator('#checksTab').click();
    await p.locator('.issue[data-check="'+k+'"]').getByRole('button',{name:'写入意见'}).click();
    await p.locator('#addNote').click();
  }
  const raw=await save(p,'original'),doc=JSON.parse(raw);
  assert.equal(doc.format,'plotnib/set-comments/1');
  assert.equal(doc.project,view.project);
  assert.equal(doc.snapshot,snapshot);
  assert.equal(doc.comments.length,3);
  assert(doc.comments.every((c,i)=>c.number===i+1 && c.targets.length===2));
  return raw;
}

// A file change disables the shared input until the asynchronous read, digest,
// validation and any dialog have finished. Avoid using a previous toast as proof.
async function load(p,data,decision=null,viaChooser=false){
  const fileData={name:'会审 交流.json',mimeType:'application/json',buffer:bytes(data)};
  if(viaChooser){
    const [chooser]=await Promise.all([p.waitForEvent('filechooser'),p.locator('#import').click()]);
    await chooser.setFiles(fileData);
  }else await p.locator('#input').setInputFiles(fileData);
  await p.waitForFunction(()=>document.querySelector('#confirm').open || !document.querySelector('#input').disabled);
  const asked=await p.locator('#confirm').isVisible();
  assert.equal(asked,!!decision,'Unexpected or missing overwrite confirmation');
  if(asked){
    assert.match(await p.locator('#ask').textContent(),/回复|试改建议|载入/);
    await p.locator('#'+decision).click();
    await p.waitForFunction(()=>!document.querySelector('#input').disabled && !document.querySelector('#confirm').open);
  }
  return p.locator('#toast').textContent();
}

async function state(p){
  return p.evaluate(()=>({
    cards:[...document.querySelectorAll('.savedNote')].map(n=>n.textContent),
    chosen:document.querySelector('.savedNote.chosen .pin')?.textContent,
    draft:document.querySelector('#opinion').value,
    targets:[...document.querySelectorAll('#draft .itemMeta')].map(n=>n.title),
    sheets:[...document.querySelectorAll('.surface')].map(n=>n.dataset.sheet),
    edits:[...document.querySelectorAll('.editCard')].map(n=>[n.dataset.client,n.textContent,n.className]),
    canExport:!document.querySelector('#exportEdits').disabled
  }));
}

async function reject(p,name,payload){
  const before=await state(p);
  const message=await load(p,payload);
  assert(await p.locator('#toast').isVisible(),name+' did not display a rejection');
  assert(message && !message.includes('已载入'),name+' must be rejected');
  assert.deepEqual(await state(p),before,name+' changed data');
  report.rejected.push(name);
}

async function expectPanel(p,client,r){
  const c=reply(p,r.number,client);
  assert.equal(await c.count(),1);
  const label=await c.locator('strong').textContent();
  assert(label.includes(r.kind) && label.toLowerCase().includes(client));
  assert.equal(await c.locator('p').textContent(),r.text);
  assert(await c.getByRole('button',{name:'用作草稿',exact:true}).isEnabled());
}

async function draft(p,client,original,r){
  await reply(p,r.number,client).getByRole('button',{name:'用作草稿',exact:true}).click();
  assert.equal(await p.locator('#opinion').inputValue(),r.text);
  assert.equal(await p.locator('#addNote').textContent(),'保存修改');
  assert.equal(await card(p,r.number).locator(':scope > p').textContent(),original.text);
  const s=await state(p);
  assert.deepEqual(s.sheets,original.targets.map(t=>t.sheet));
  assert.equal(s.targets.length,original.targets.length);
  for(const [i,t] of original.targets.entries()){
    assert(s.targets[i].startsWith(t.sheet));
    assert.deepEqual([...s.targets[i].matchAll(/#([0-9A-F]+)/g)].map(m=>m[1]),t.handles);
  }
}

async function cancel(p){
  await p.locator('#draft [aria-label="取消当前意见"]').click();
  await p.locator('#yes').click();
  await p.waitForFunction(()=>!document.querySelector('#opinion').value);
}

async function pendingTransfer(p){
  // The browser clipboard is never read or written, including on regression.
  const fake=await p.evaluateHandle(()=>{
    let copies=0;
    const own=Object.getOwnPropertyDescriptor(navigator,'clipboard');
    const stub={writeText:async()=>{copies++}};
    Object.defineProperty(navigator,'clipboard',{configurable:true,value:stub});
    return {count:()=>copies,restore:()=>{
      if(own)Object.defineProperty(navigator,'clipboard',own);else delete navigator.clipboard;
    }};
  });
  let downloads=0;
  const count=()=>{downloads++};
  p.on('download',count);
  try{
    for(const selector of ['#export','#copy','#giveAI']){
      const before=await state(p);
      await p.locator(selector).click();
      if(await p.locator('#confirm').isVisible())await p.locator('#no').click();
      assert(!(await p.locator('#handoff').isVisible()));
      assert.deepEqual(await state(p),before,selector+' must never accept a pending reply');
      assert.match(await p.locator('#toast').textContent(),/草稿|保存|取消|未提交/);
    }
    assert.equal(downloads,0);
    assert.equal(await fake.evaluate(x=>x.count()),0);
  }finally{
    p.off('download',count);
    await fake.evaluate(x=>x.restore());
    await fake.dispose();
  }
  report.checks.push('no implicit draft acceptance on export or copy');
}

async function badFiles(p,raw){
  const valid=item(2,'待核','核对层高'), clean=batch(raw,'agy',valid);
  const cases={
    'changed snapshot':{...clean,snapshot:other(snapshot)},
    'different comments':{...clean,commentsSha256:other(hash(raw))},
    'digest case':{...clean,commentsSha256:hash(raw).toUpperCase()},
    'digest format':{...clean,commentsSha256:'0'},
    'reserved client':{...clean,client:'both'},
    'client casing':{...clean,client:'Codex'},
    'extra root field':{...clean,extra:true},
    'wrong format':{...clean,format:'plotnib/set-reply/2'},
    'no replies':{...clean,replies:[]},
    'duplicate number':batch(raw,'agy',valid,valid),
    'duplicate JSON key':Buffer.from('{"client":"agy",'+JSON.stringify(clean).slice(1)),
    'invalid UTF-8':Buffer.from([0x7b,0xff,0x7d]),
    'oversized JSON':Buffer.concat([bytes(clean),Buffer.alloc(1024*1024,32)])
  };
  for(const [name,bad] of Object.entries(cases))await reject(p,name,bad);
  // Every batch below starts with a valid entry. A failure must be atomic.
  const changes={
    'bad number zero':{number:0},'bad number high':{number:4},'string number':{number:'1'},
    'fractional number':{number:1.5},'boolean number':{number:true},'unknown item field':{targets:[]},
    'bad category':{kind:'已改图'},'empty text':{text:''},'whitespace':{text:' '},
    'over 1000':{text:'🌳'.repeat(1001)},'NUL':{text:'窗\u0000台'},'CR':{text:'窗\r台'},
    'C1':{text:'窗\u0085台'},'bidi':{text:'窗\u202e台'},'isolate':{text:'窗\u2067台'},
    'unpaired surrogate':{text:'窗\ud800台'}
  };
  for(const [name,patch] of Object.entries(changes)){
    await reject(p,name,batch(raw,'agy',valid,{...item(1,'建议','核对窗台'),...patch}));
  }
}

async function review(p,raw){
  const doc=JSON.parse(raw),a=item(1,'建议','复核首层南窗和立面分格。\n保留原有洞口。'),
    b=item(2,'待核','请复核上下层窗台标高。'), c=item(1,'有差异','按原图复核六对窗的窗框位置。');
  const agy=batch(raw,'agy',a,b),codex=batch(raw,'codex',c);
  await reject(p,'no comments loaded',agy);
  assert.match(await load(p,raw,null,true),/已载入 3 条意见/);
  await badFiles(p,raw);
  assert.equal(await p.locator('.assistantReply').count(),0);
  await p.locator('#opinion').fill('我的临时意见');
  await reject(p,'unsaved new comment',agy);
  await p.locator('#opinion').fill('');
  for(const data of [agy,codex]){
    assert.match(await load(p,data,null,true),/已载入 \d+ 条回复/);
    for(const r of data.replies)await expectPanel(p,data.client,r);
  }
  assert.equal(await card(p,1).locator('.assistantReply').count(),2);
  assert.equal(await p.locator('.assistantReply').count(),3);
  assert((await save(p,'both')).equals(raw),'Replies changed the comments export');
  await shot(p,'both-clients');
  report.checks.push('same-number clients','unchanged bytes');

  const newer=item(1,'建议','按建筑平面核对窗两侧墙垛，并在立面复查分格。');
  const extra=item(3,'待核','核对屋面和楼梯上人孔。');
  const replace=batch(raw,'agy',newer,extra);
  const before=await state(p);
  await load(p,replace,'no');
  assert.deepEqual(await state(p),before);
  assert.equal(await reply(p,3,'agy').count(),0);
  await load(p,replace,'yes');
  for(const r of [newer,b,extra])await expectPanel(p,'agy',r);
  await expectPanel(p,'codex',c);
  report.checks.push('cancel whole reply update','confirm selective replacement');

  await draft(p,'agy',doc.comments[0],newer);
  await shot(p,'pending-draft');
  await pendingTransfer(p);
  await reject(p,'unsaved edit',batch(raw,'codex',item(3,'待核','未处理的新记录')));
  await cancel(p);
  await expectPanel(p,'agy',newer);
  await expectPanel(p,'codex',c);
  assert((await save(p,'cancelled')).equals(raw));
  report.checks.push('cancel edit preserves both','draft only');

  await draft(p,'codex',doc.comments[0],c);
  await p.locator('#opinion').press('Control+Enter');
  assert.equal(await p.locator('.assistantReply').count(),0);
  const result=await save(p,'edited');
  assert.notEqual(hash(result),hash(raw));
  doc.comments[0].text=c.text;
  assert.deepEqual(JSON.parse(result),doc,'Only the selected comment text may change');
  await reject(p,'stale reply after commit',agy);
  const updated=item(2,'建议','修改后再次核对层高。');
  await load(p,batch(result,'codex',updated));
  await expectPanel(p,'codex',updated);
  report.checks.push('commit keeps target identities','stale batch invalidated','new digest accepted');
}

function move(doc,n,sheet,dy){
  const target=doc.comments[n-1].targets.find(t=>t.sheet===sheet);
  return {number:n,sheet,op:'move',handle:target.handles[0],by:[0,dy]};
}
const edits=(raw,client,...changes)=>({format:'plotnib/set-edits/1',snapshot,commentsSha256:hash(raw),client,changes});
const panel=(p,n,id)=>p.locator('.editNote').filter({has:p.locator('.headRow .pin').filter({hasText: new RegExp('^'+n+'$')})})
  .locator('.editCard[data-client="'+id+'"]');
const selectEdit=(p,n,id)=>panel(p,n,id).locator('.acceptEdit').click();
const selected=p=>p.locator('.editCard.accepted').evaluateAll(xs=>xs.map(x=>x.dataset.client));
async function exportTrial(p,key,wanted,ids){
  await p.locator('#exportEdits').click();
  assert.match(await p.locator('#ask').textContent(),/副本试改/);
  const message=await p.locator('#details').textContent();
  for(const id of ids)assert(message.includes(id),'Unidentified source in export confirmation');
  const [d]=await Promise.all([p.waitForEvent('download'),p.locator('#yes').click()]);
  const output=file(key+'.json');
  await d.saveAs(output);
  assert.equal(await d.failure(),null);
  const bytes=fs.readFileSync(output),doc=JSON.parse(bytes);
  assert.equal(doc.format,'plotnib/trial/1');
  assert.equal(doc.project,view.project);
  const grouped=new Map();
  for(const {sheet,number,...op} of wanted){
    if(!grouped.has(sheet))grouped.set(sheet,[]);
    grouped.get(sheet).push(op);
  }
  assert.deepEqual(doc.drawings.map(x=>x.sheet),[...grouped.keys()]);
  for(const {sheet,plan} of doc.drawings){
    assert.equal(plan.base,view.drawings.find(r=>r.drawing.name===sheet).drawing.sha);
    assert.equal(plan.format,'plotnib/1');
    assert.deepEqual(plan.operations,grouped.get(sheet));
  }
  report.downloads[key]={bytes:bytes.length,sha256:hash(bytes)};
}

// The default workflow requires no client setup and no reimport of the notes
// just authored in this tab. No actual clipboard or model is accessed.
async function oneHandoff(p,raw){
  const open=p.locator('#giveAI'),dialog=p.locator('#handoff');
  await open.click();
  await dialog.waitFor();
  await p.locator('input[name="giveTask"][value="edits"]').check();
  const [d]=await Promise.all([p.waitForEvent('download'),p.locator('#giveFile').click()]);
  assert.equal(d.suggestedFilename(),'handoff.json');
  await d.saveAs(file('handoff.json'));
  const task=JSON.parse(fs.readFileSync(file('handoff.json')));
  assert.equal(task.format,'plotnib/handoff/1');
  assert.equal(task.client,'generic');
  assert.deepEqual(task.templates.edits,edits(raw,'generic'));
  assert.deepEqual(task.templates.reply,batch(raw,'generic'));
  const target=move(JSON.parse(raw),1,'plan.dwg',25);
  const answer={...task.templates.edits,changes:[target]};
  const input=p.locator('#givePaste');
  await p.locator('#giveIn').click();
  await input.fill(JSON.stringify({...answer,client:'generic\n'}));
  await p.locator('#giveApply').click();
  await p.locator('#giveStatus.bad').waitFor();
  assert.equal(await p.locator('.editCard').count(),0);
  await input.fill(JSON.stringify(answer));
  await p.locator('#giveApply').click();
  await dialog.waitFor({state:'hidden'});
  assert.equal(await p.locator('.editCard').count(),1);
  assert.deepEqual(await selected(p),[]);
  await selectEdit(p,1,'generic');
  await exportTrial(p,'default-handoff',[target],['generic']);
  assert((await save(p,'after-handoff')).equals(raw));
  // Cancelling a same-ID replacement must retain the draft response as well
  // as the original choice. The confirmation dialog is nested in this path.
  await open.click();
  await p.locator('#giveIn').click();
  await input.fill(JSON.stringify(answer));
  await p.locator('#giveApply').click();
  await p.locator('#no').click();
  await p.locator('#giveStatus').waitFor();
  assert(await dialog.isVisible());
  assert.equal(await input.inputValue(),JSON.stringify(answer));
  assert.deepEqual(await selected(p),['generic']);
  await p.locator('#giveClose').click();
  report.checks.push('default handoff to pasted response to trial','cancel nested replace preserves draft and selection');
}

async function arbitrarySources(p,raw){
  const doc=JSON.parse(raw),a='desk_5-'+'w'.repeat(25),b='assistant',c='q';
  const plan=move(doc,1,'plan.dwg',20),front=move(doc,1,'front.dwg',30),
    section=move(doc,2,'section.dwg',50),roof=move(doc,3,'roof.dwg',40),stair=move(doc,3,'stair.dwg',40);
  const conflict={...front,number:2,by:[0,60]};
  assert(doc.comments[1].targets.some(t=>t.sheet===front.sheet && t.handles.includes(front.handle)));
  const alone=edits(raw,a,plan,front),answer=item(1,'建议','先核对入口上方的窗。');
  assert.equal(a.length,32);
  await load(p,raw);
  await load(p,batch(raw,a,answer));
  await expectPanel(p,a,answer);
  await p.locator('#editsTab').click();
  assert.doesNotMatch(await p.locator('#editIntro').textContent(),/agy|codex|交叉|两位|另一位/i);
  await load(p,alone);
  const first=panel(p,1,a);
  assert.equal(await first.count(),1);
  assert.equal(await p.locator('.editNote .same,.editNote .diff').count(),0);
  assert.doesNotMatch(await p.locator('#editIntro').textContent(),/交叉|两位|另一位/);
  assert(await p.locator('#exportEdits').isDisabled());
  await selectEdit(p,1,a);
  assert.deepEqual(await selected(p),[a]);
  await exportTrial(p,'single-source',[plan,front],[a]);
  await shot(p,'single-source');
  report.checks.push('one 32-character custom source from reply through trial download');

  // Reject the entire payload before it can modify a card, selection or draft.
  const invalid=['','both','prototype','constructor','__proto__','1desk','-desk','_desk','Desk',
    'desk.v1','desk ',' desk','助理','a'.repeat(33),'id\n','id\r\n','id\u2028','id\u2029','id\u0000','x\ny',1,null,['valid'],{}];
  for(const [i,id] of invalid.entries()){
    await reject(p,'reply ID '+i,batch(raw,id,answer));
    await reject(p,'edit ID '+i,{...alone,client:id});
  }
  await reject(p,'edit note digest',{...alone,commentsSha256:other(hash(raw))});
  await reject(p,'edit snapshot digest',{...alone,snapshot:other(snapshot)});
  await reject(p,'outside target',edits(raw,b,plan,{...stair,number:1}));
  await reject(p,'duplicate target',edits(raw,b,front,conflict));
  await reject(p,'extra edit field',edits(raw,b,{...front,client:c}));
  // A second source appears only on import. Reordering equivalent changes
  // must not affect the signature or select that source implicitly.
  await load(p,edits(raw,b,front,plan,section));
  assert.equal(await p.locator('.editNote .same').count(),1);
  assert.match(await p.locator('#editIntro').textContent(),/2 个来源/);
  assert.deepEqual(await selected(p),[a]);
  await selectEdit(p,2,b);
  const third=edits(raw,c,{...plan,by:[0,75]},conflict,roof,stair);
  await load(p,third);
  assert.match(await p.locator('#editIntro').textContent(),/3 个来源/);
  assert.match(await p.locator('.editNote').first().locator('.diff').textContent(),/2 种建议/);
  for(const [source,variant] of [[a,1],[b,1],[c,2]]){
    const ref=panel(p,1,source);
    assert((await ref.locator('strong').textContent()).includes('方案 '+variant));
  }
  await selectEdit(p,2,c);
  assert.match(await p.locator('#toast').textContent(),/同一图元/);
  assert.deepEqual(await selected(p),[a,b]);
  await selectEdit(p,3,c);
  assert.deepEqual(await selected(p),[a,b,c]);
  await p.locator('#previewSet').click();
  assert.match(await p.locator('.switchEdit').textContent(),/预览已选改动/);
  await exportTrial(p,'three-sources',[plan,front,section,roof,stair],[a,b,c]);
  await shot(p,'three-sources');
  report.checks.push('three optional sources, two variants and a rejected conflict','five sheets combined across sources');

  const replace=edits(raw,b,{...section,by:[0,80]});
  const before=await state(p);
  await load(p,replace,'no');
  assert.deepEqual(await state(p),before);
  await load(p,replace,'yes');
  assert.deepEqual(await selected(p),[a,c]);
  await selectEdit(p,2,b);
  assert.deepEqual(await selected(p),[a,b,c]);
  await load(p,batch(raw,b,item(1,'待核','核对剖面。')));
  await load(p,batch(raw,c,item(1,'有差异','核对上人孔。')));
  assert.equal(await card(p,1).locator('.assistantReply').count(),3);
  await expectPanel(p,a,answer);
  await draft(p,a,doc.comments[0],answer);
  await reject(p,'draft blocks edit replacement',alone);
  await p.locator('#addNote').click();
  assert.equal(await p.locator('.assistantReply').count(),0);
  await p.locator('#editsTab').click();
  assert.equal(await p.locator('.editCard').count(),0);
  assert(await p.locator('#exportEdits').isDisabled());
  await reject(p,'superseded edit digest',alone);
  report.checks.push('preserve other picks on replace','three reply sources and full invalidation on note change');
}

async function reachable(el){
  await el.scrollIntoViewIfNeeded();
  assert(await el.evaluate(e=>{
    const b=e.getBoundingClientRect(),x=b.left+b.width/2,y=b.top+b.height/2;
    return b.left>=-1 && b.right<=innerWidth+1 && b.top>=-1 && b.bottom<=innerHeight+1 &&
           e.contains(document.elementFromPoint(x,y));
  }),'Mobile control is clipped or covered');
}

async function compact(p,raw){
  // Keep the same JSON fields, but change whitespace and include a UTF-8 BOM.
  // Hash the exact incoming bytes, never a reserialization or decoded text.
  const different=Buffer.from('\ufeff'+JSON.stringify(JSON.parse(raw))+'\r\n');
  const literal=item(1,'建议','只读说明 <b id="reply-marker">示例</b> <button>标记</button> & 图元名称');
  const limit=item(3,'待核','🌳'.repeat(1000));
  assert.match(await load(p,different),/已载入 3 条意见/);
  await reject(p,'same JSON different bytes',batch(raw,'agy',literal));
  await load(p,batch(different,'agy',literal,limit));
  await expectPanel(p,'agy',literal);await expectPanel(p,'agy',limit);
  assert.equal(await p.locator('#reply-marker,.assistantReply p *').count(),0);
  assert.equal(await reply(p,1,'agy').locator('button').count(),1);
  assert((await save(p,'exact-utf8')).equals(different),'Unedited import bytes changed');
  await reply(p,1,'agy').scrollIntoViewIfNeeded();
  const overflow=await p.evaluate(()=>Math.max(document.documentElement.scrollWidth-document.documentElement.clientWidth,
    ...[...document.querySelectorAll('.assistantReply')].map(el=>el.scrollWidth-el.clientWidth)));
  assert(overflow<=1,'Narrow reply overflow: '+overflow);
  await shot(p,'mobile');
  const panel=reply(p,3,'agy');
  await reachable(panel.locator('strong'));
  const toggle=panel.getByRole('button',{name:'展开全文'});
  await toggle.click();
  assert.equal(await panel.getByRole('button',{name:'收起'}).getAttribute('aria-expanded'),'true');
  assert(!await panel.locator('p').evaluate(p=>p.classList.contains('folded')));
  await panel.getByRole('button',{name:'收起'}).click();
  assert.equal(await toggle.getAttribute('aria-expanded'),'false');
  await reachable(panel.getByRole('button',{name:'用作草稿'}));
  await shot(p,'mobile-long');
  const client='w'.repeat(32);
  await load(p,batch(different,client,literal));
  const imported=JSON.parse(raw);
  await load(p,edits(different,client,move(imported,1,'plan.dwg',25)));
  await selectEdit(p,1,client);
  const maxOverflow=await p.evaluate(()=>Math.max(document.documentElement.scrollWidth-innerWidth,
    ...[...document.querySelectorAll('.switchEdit,.editCard,.mast')].map(n=>n.scrollWidth-n.clientWidth)));
  assert(maxOverflow<=1,'Long source or header overflow: '+maxOverflow);
  await reachable(p.locator('#giveAI'));
  await reachable(p.locator('.switchEdit button').last());
  await shot(p,'mobile-source');
  await p.locator('#notesTab').click();
  await reachable(reply(p,1,client).locator('strong'));
  await draft(p,'agy',JSON.parse(raw).comments[2],limit);
  const input=p.locator('#opinion');
  assert(await input.evaluate(t=>{
    const r=t.getBoundingClientRect();
    return document.activeElement===t && r.top>=-1 && r.bottom<=innerHeight+1;
  }),'Long mobile draft is not focused in the viewport');
  await input.press('Control+End');
  assert.equal(await input.evaluate(e=>e.selectionStart),limit.text.length);
  await reachable(p.locator('#addNote'));
  await shot(p,'mobile-edit');
  await cancel(p);
  await draft(p,'agy',JSON.parse(raw).comments[0],literal);
  assert.equal(await p.locator('#reply-marker').count(),0);
  await cancel(p);
  await p.locator('[aria-label="删除第 2 条意见"]').click();
  await p.locator('#yes').click();
  await p.waitForFunction(()=>document.querySelectorAll('.savedNote').length===2);
  assert.equal(await p.locator('.assistantReply').count(),0);
  await reject(p,'stale after renumber',batch(different,'agy',literal));
  report.checks.push('byte pin with BOM','literal markup','1000 Unicode code points','mobile draft reachable','delete and renumber');
}

(async()=>{
  const browser=await chromium.launch({headless:true});
  let p;
  try{
    report.browser=browser.version();
    p=await open(browser);
    const raw=await author(p);
    await oneHandoff(p,raw);
    await p.context().close();
    p=await open(browser);
    await review(p,raw);
    await p.context().close();
    p=await open(browser);
    await arbitrarySources(p,raw);
    await p.context().close();
    p=await open(browser,320,640);
    await compact(p,raw);
    assert(fs.readFileSync(file('original.json')).equals(raw),'The original download changed');
    assert.deepEqual(report.network,[]);
    assert.deepEqual(report.errors,[]);
    assert.equal(hash(fs.readFileSync(input)),hash(html));
    report.pass=true;
    console.log('PASS one source, optional cross-review, legacy IDs and byte-bound edits, rejected batches:',report.rejected.length,path.basename(dir));
  }catch(error){
    if(p && !p.isClosed())await shot(p,'failure').catch(()=>{});
    throw error;
  }finally{
    fs.writeFileSync(file('report.json'),JSON.stringify(report,null,2)+'\n');
    await browser.close();
  }
})().catch(e=>{console.error('FAIL',path.basename(dir),e);process.exitCode=1});
