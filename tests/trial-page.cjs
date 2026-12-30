// Optional acceptance test for the offline trial UI. Use the local build only.
'use strict';
const assert=require('node:assert/strict'),fs=require('node:fs'),path=require('node:path'),os=require('node:os');
const {pathToFileURL}=require('node:url');
const {chromium}=require('playwright');
const input=path.resolve(process.argv[2]),out=fs.mkdtempSync(path.join(process.argv[3]||os.tmpdir(),'trial-page-'));
const dir=process.argv[4]&&path.resolve(process.argv[4]);
const read=p=>JSON.parse(fs.readFileSync(p));
const first=(folder,re)=>{const matches=fs.readdirSync(folder).filter(n=>re.test(n));assert.equal(matches.length,1);return path.join(folder,matches[0]);};
const model={format:'plotnib/trial-base/1',project:'e'.repeat(64),code:'p0001',
  drawings:[{sheet:'plan.dwg',base:'b'.repeat(64)},{sheet:'front.dwg',base:'c'.repeat(64)}]};
const sample={format:'plotnib/trial/1',project:model.project,title:'两图调整',drawings:model.drawings.map(({sheet,base},i)=>
  ({sheet,plan:{format:'plotnib/1',base,title:'局部试改 '+sheet.slice(0,-4),
    operations:[...(!i?[{op:'copy',handle:'28',by:[40,20]}]:[]),{op:'move',handle:'28',by:[0,50]}]}}))};
const base=dir?read(first(path.join(dir,'project/.plotnib/project/tasks'),/^trial-base-p0001-.*\.json$/)):model;
const batch=dir?read(path.join(dir,'two.json')):sample;
const upload=body=>({name:'data.json',mimeType:'application/json',buffer:Buffer.isBuffer(body)?body:Buffer.from(typeof body==='string'?body:JSON.stringify(body))});
const [one,two]=batch.drawings.map(o=>o.plan);
const context={format:'dwg-context/1',name:'plan.dwg',sha:one.base,unit:'Millimeters',layers:[{name:'墙',color:7}],
  rows:[{h:one.operations[0].handle,type:'LINE',layer:'墙',parts:[[0,0,0,900,0]]}],selected:[one.operations[0].handle]};
if(dir){
  const crypto=require('node:crypto');
  const key=crypto.createHash('sha256').update('PLAN.DWG').digest('hex').slice(0,20);
  const task=read(first(path.join(dir,'project/.plotnib',key,'tasks'),/^task-v0001-.*\.json$/));
  assert.equal(task.sha,one.base);
  Object.assign(context,task,{selected:[...new Set(one.operations.map(op=>op.handle).filter(Boolean))]});
  assert(context.selected.every(h=>task.rows.some(row=>row.h===h)));
  if(one.operations.some(op=>op.op==='insert')){
    const vm=require('node:vm');
    const review=vm.runInNewContext(fs.readFileSync(path.join(__dirname,'../web/geometry.js'),'utf8')+
      '\n;({proposal,validateContext})',{});
    const result=review.proposal(one,review.validateContext(structuredClone(context)),new Set(context.selected));
    const added=result.after.filter(row=>row.type==='INSERT');
    assert(added.length&&added.every(row=>row.placement&&row.parts.length>1));
    fs.writeFileSync(path.join(out,'insert-preview.json'),JSON.stringify(added.map(row=>row.parts)));
  }
}
const errors=[],network=[];
async function test(browser,width,height){
  const c=await browser.newContext({viewport:{width,height},offline:true,acceptDownloads:true});
  const p=await c.newPage();p.setDefaultTimeout(5000);
  p.on('pageerror',e=>errors.push(e.message));
  p.on('console',e=>{if(e.type()==='error')errors.push(e.text());});
  p.on('request',r=>{if(!/^(?:file|blob|data):/.test(r.url()))network.push(r.url());});
  const L=s=>p.locator(s),click=s=>L(s).click(),btn=n=>click('[data-do="'+n+'"]');
  const snap=k=>p.screenshot({path:path.join(out,k+'-'+width+'.png')});
  const check=async()=>{
    const overflow=await p.evaluate(()=>{
      const root=document.getElementById('cad').shadowRoot;
      return [document.documentElement,root.getElementById('work'),root.getElementById('dialog'),
        root.getElementById('info'),...root.querySelectorAll('button')].filter(n=>n.clientWidth&&
          n.scrollWidth>n.clientWidth+2).map(n=>n.id||n.innerText.slice(0,24));
    });
    assert.deepEqual(overflow,[]);
    const misplaced=await L('#dialog[open] #symbolGrid article').evaluateAll(cards=>cards.filter(article=>{
      const canvas=article.querySelector('canvas'),a=article.getBoundingClientRect(),b=canvas.getBoundingClientRect();
      return b.top<a.top||b.left<a.left||b.right>a.right||b.bottom>article.querySelector('strong').getBoundingClientRect().top||
        Math.min(b.width,b.height)<30||getComputedStyle(canvas).touchAction==='none';
    }).map(el=>el.dataset.index));
    assert.deepEqual(misplaced,[],'Block thumbnails must remain inside their own cards');
  };
  const choose=async(id,file)=>{
    const pending=p.waitForEvent('filechooser');await click(id);
    await (await pending).setFiles(upload(file));
    await L('#trTitle:enabled').waitFor({state:'attached'});
  };
  try{
    await p.goto(pathToFileURL(input).href);await L('h1').waitFor();await check();
    await L('#openfile').setInputFiles(upload(context));
    await L('#intro').waitFor({state:'hidden'});
    if(dir&&one.operations.some(op=>op.op==='insert')){
      await btn('symbols');await L('#symbolGrid article').first().waitFor();
      const first=L('#symbolGrid article').first(),label=first.locator('.symMeta');
      assert.match(await first.innerText(),/基点已知/);
      const previous=await label.innerText();
      await first.locator('[data-symbol="cycle"]').click();
      assert.notEqual(previous,await label.innerText());
      await check();await snap('catalog');
      const handle=(await label.innerText()).split('#').at(-1);
      await L('#symbolQuery').fill('#'+handle);
      assert.equal(await L('#symbolGrid article').count(),1);
      await first.locator('[data-symbol="pick"]').click();
      await L('#goal').fill('在已选窗旁边试排相同窗块');await btn('previewTask');
      const task=await L('#draft').inputValue();
      assert(task.includes('"placement"')&&task.includes('"handle": "'+handle+'"'));
      for(const h of context.selected)assert(task.includes('"handle": "'+h+'"'));
      await p.keyboard.press('Escape');await btn('symbols');
      await L('#symbolQuery').fill('#'+handle);
      await first.locator('[data-symbol="pick"]').click();
      assert((await L('#selection').innerText()).includes('已选 '+context.selected.length+' 个图元'));
    }
    await btn('accept');await L('#answer').fill(JSON.stringify(one));await btn('check');
    await L('[data-do="export"]').waitFor();
    if(dir&&one.operations.some(op=>op.op==='insert')){
      await L('#result [data-do="jump"]').filter({hasText:'轮廓预览'}).click();
      await check();if(width===1440)await snap('symbol');
    }
    await btn('trial');await L('#trStart').waitFor();await check();
    await choose('#trLoad','{"format":1,"format":2}');
    await L('#trMessage.invalid').waitFor();assert.equal(await L('#trWork').isVisible(),false);
    await choose('#trLoad',base);await L('#trWork').waitFor();
    await choose('#trSingle',two);
    await L('#trMessage.invalid').waitFor();assert.equal(await L('.trrow').count(),0);
    await click('#trCurrent');
    assert.equal(await L('.trrow').count(),1);
    assert.equal(await L('#trSheet').inputValue(),'front.dwg');
    await choose('#trSingle',two);
    assert.equal(await L('.trrow').count(),2);
    await L('#trTitle').fill(batch.title);
    await L('.trrow summary').first().click();await check();await snap('packed');
    const steps=await L('.trrow pre').first().innerText();
    assert(steps.includes('复制 #'+one.operations[0].handle)&&steps.includes('移动 #'+one.operations[1].handle));
    if(dir&&one.operations.some(o=>o.op==='insert'))assert(steps.includes('C1')&&steps.includes('90°'));
    const pending=p.waitForEvent('download');await click('#trDownload');
    const file=path.join(out,'packed-'+width+'.json');
    await (await pending).saveAs(file);assert.deepEqual(read(file),batch);
    await click('#trReset');await click('#trKeep');assert.equal(await L('.trrow').count(),2);
    await p.keyboard.press('Escape');await L('#dialog').waitFor({state:'hidden'});
    await btn('trial');assert.equal(await L('.trrow').count(),2);
    await L('.trrow button').last().click();assert.equal(await L('.trrow').count(),1);
    await L('.trrow button').last().click();
    await choose('#trMulti',{...batch,project:'9'.repeat(64)});
    await L('#trMessage.invalid').waitFor();assert.equal(await L('.trrow').count(),0);
    await choose('#trMulti',batch);assert.equal(await L('.trrow').count(),2);
    await check();await click('#trReset');await click('#trClear');
    assert.equal(await L('#trDownload').isDisabled(),true);
    await choose('#trLoad',Buffer.from([0xff,0xfe,0x61]));
    await L('#trMessage.invalid').waitFor();
    await choose('#trLoad',Buffer.alloc(1048577));
    await L('#trMessage.invalid').waitFor();
    assert.equal(await L('#trWork').isVisible(),false);
    await choose('#trLoad',base);
    const injection=structuredClone(one);injection.title='<img src=x onerror=alert(1)>';
    await choose('#trSingle',injection);await click('.trrow summary');
    assert.equal(await L('.trrow img').count(),0);assert.equal(await L('.trrow p').innerText(),injection.title);
    await check();await click('#trReset');await click('#trClear');
    await snap('start');
    if(!dir){
      await p.keyboard.press('Escape');
      const fake=structuredClone(context);
      fake.sha='f'.repeat(64);fake.layers.push({name:'不可见',off:true});
      fake.rows=Array.from({length:15},(_,i)=>({h:(i+32).toString(16).toUpperCase(),type:'INSERT',
        layer:i===14?'不可见':'墙',block:i===13?'<img src=x>':('桌椅 '+i),locked:i===13,
        parts:[[0,100*i,0,100*i+50,0,100*i+50,40,100*i,40,100*i,0],[1,100*i+25,20,7]]}));
      await L('#openfile').setInputFiles(upload(fake));
      await btn('compose');await btn('symbols');
      assert.equal(await L('#symbolGrid article').count(),12);
      await click('[data-symbol="next"]');assert.equal(await L('#symbolGrid article').count(),2);
      await click('[data-symbol="prev"]');await check();
      await L('#symbolQuery').fill('不可见');assert.equal(await L('#symbolGrid article').count(),0);
      await L('#symbolQuery').fill('<img');assert.equal(await L('#symbolGrid img').count(),0);
      assert((await L('#symbolGrid').innerText()).includes('只读参考'));
      await click('[data-symbol="locate"]');await L('#dialog').waitFor({state:'hidden'});
    }
    console.log('PASS',width,height,'trial, downloads, reset, invalid data and text safety');
  }catch(e){
    await snap('failure');
    console.log('Failure',width,errors,await L('#message,#trMessage').allTextContents());throw e;
  }finally{await c.close();}
}
(async()=>{
  console.log(out);
  const b=await chromium.launch({headless:true});
  try{
    for(const [w,h] of [[1440,900],[390,844],[320,720],[768,970],[1024,768]])await test(b,w,h);
    assert.deepEqual(errors,[]);assert.deepEqual(network,[]);
    console.log('PASS',dir?'real CAD test handoff':'synthetic handoff','offline');
  }finally{await b.close();}
})().catch(e=>{console.error(e);process.exitCode=1;});
