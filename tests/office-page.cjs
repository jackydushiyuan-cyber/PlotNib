// Optional offline acceptance. Requires Playwright plus its Chromium browser.
'use strict';
const path=require('node:path'),fs=require('node:fs'),os=require('node:os');
const {pathToFileURL}=require('node:url'),assert=require('node:assert/strict');
const {createHash}=require('node:crypto');
const {chromium}=require('playwright');
const root=path.join(__dirname,'..');
const page=path.resolve(process.argv[2]||path.join(root,'build/office-start.html'));
const out=fs.mkdtempSync(path.join(process.argv[3]||os.tmpdir(),'office-page-'));
// An optional second synthetic export can come directly from the portable workbench.
const project=process.argv[4]?path.resolve(process.argv[4]):path.join(root,'tests/design/project.json');
const spec=fs.readFileSync(project);
const sources=JSON.parse(spec).sources;
const entry=(op,n)=>sources.flatMap(s=>s.entries).find(e=>e.rule?.key==='window_width_mm'&&e.rule.op===op&&e.rule.value===n).id;
const selected=[entry('eq',1500),entry('min',1600)],pending=entry('max',1200);
const digest=createHash('sha256').update(spec).digest('hex');
const jsonFile=body=>({name:'test.json',mimeType:'application/json',buffer:Buffer.from(body)});
const errors=[],network=[];
async function test(browser,width,height){
  const ctx=await browser.newContext({viewport:{width,height},offline:true,acceptDownloads:true});
  const p=await ctx.newPage();p.setDefaultTimeout(5000);
  p.on('console',m=>{if(m.type()==='error')errors.push(m.text());});
  p.on('pageerror',e=>errors.push(e.message));
  p.on('request',r=>{if(!r.url().startsWith('file:')&&!r.url().startsWith('blob:'))network.push(r.url());});
  await p.goto(pathToFileURL(page).href);
  const L=s=>p.locator(s);
  const capture=name=>p.screenshot({path:path.join(out,name+'-'+width+'.png'),fullPage:true});
  const check=async()=>{
    const layout=await p.evaluate(()=>({w:innerWidth,overflow:document.documentElement.scrollWidth-innerWidth,
      paper:document.querySelector('#paper').getBoundingClientRect().height,
      cut:[...document.querySelectorAll('button,.value,dd')].filter(n=>n.offsetWidth&&n.scrollWidth>n.clientWidth+2).map(n=>n.textContent)}));
    assert(!layout.overflow&&layout.paper>=180&&!layout.cut.length,JSON.stringify(layout));
    assert.deepEqual(errors,[]);assert.deepEqual(network,[]);
  };
  const save=async name=>{
    const [d]=await Promise.all([p.waitForEvent('download'),L('#save').click()]);
    assert.equal(d.suggestedFilename(),'office-brief.json');
    const file=path.join(out,name+'-'+width+'.json');
    await d.saveAs(file);return JSON.parse(fs.readFileSync(file,'utf8'));
  };
  assert.deepEqual(errors,[]);
  assert.equal(await L('h1').textContent(),'五层办公楼');
  assert.equal(await L('#roof').textContent(),'18.000 m');
  assert.equal(await L('#rise').textContent(),'150 mm');
  assert.equal(await L('g.window').count(),30);
  await capture('front');await check();
  await L('#view-0').click();assert.equal(await L('g.window').count(),12);
  const base=await L('#drawing').getAttribute('viewBox');
  await L('#plus').click();
  const zoomed=await L('#drawing').getAttribute('viewBox');assert.notEqual(zoomed,base);
  await L('#paper').focus();await p.keyboard.press('ArrowRight');
  assert.notEqual(await L('#drawing').getAttribute('viewBox'),zoomed);
  await L('#fit').click();assert.equal(await L('#drawing').getAttribute('viewBox'),base);
  await L('#view-0').focus();await p.keyboard.press('ArrowRight');
  assert.equal(await L('[role=tab][aria-selected=true]').getAttribute('id'),'view-1');
  for(const id of [1,3,4,2,0]){
    await L('#view-'+id).click();
    assert.equal(await L('#drawing').getAttribute('data-sheet'),String(id));
    assert((await L('g.model > *').count())>70);
    if(width===1536||width===390)await capture('sheet-'+id);
  }
  await L('#windowWidth').selectOption('2100');
  await L('#floorHeight').selectOption('3360');
  await L('#lobbySetback').selectOption('900');
  assert.equal(await L('#roof').textContent(),'16.800 m');
  assert.equal(await L('#rise').textContent(),'140 mm');
  assert.equal(await L('g.window line').first().getAttribute('x2'),'2100');
  const manual=await save('manual');
  assert.deepEqual(manual,{format:'plotnib/office-brief/1',windowWidth:2100,floorHeight:3360,lobbySetback:900,sourceSha256:null,entries:[]});
  await L('#reset').click();assert.equal(await L('#windowWidth').inputValue(),'1800');
  await L('#brief').setInputFiles(jsonFile(JSON.stringify(manual)));
  await p.waitForFunction(()=>document.querySelector('#windowWidth').value==='2100');
  await L('#brief').setInputFiles(jsonFile('{"action":"run",'+JSON.stringify(manual).slice(1)));
  await L('#message.error').waitFor();assert.equal(await L('#windowWidth').inputValue(),'2100');
  await L('#spec').setInputFiles(project);
  const disabled=L('[data-entry="'+pending+'"]');
  await disabled.waitFor();
  assert.equal(await disabled.isDisabled(),true);
  for(const id of selected)await L('[data-entry="'+id+'"]').check();
  assert.match(await L('#decision').textContent(),/1500/);
  assert((await L('#decision li').count())>0);
  assert.equal(await L('#windowWidth').inputValue(),'2100');
  await check();await capture('decision');
  await L('.apply button').click();assert.equal(await L('#windowWidth').inputValue(),'1500');
  const confirmed=await save('confirmed');
  assert.deepEqual(confirmed,{...manual,windowWidth:1500,entries:selected,sourceSha256:digest});
  await L('#brief').setInputFiles(jsonFile(JSON.stringify(confirmed)));
  await L('#spec-hint').filter({hasText:'待核'}).waitFor();
  await L('#spec').setInputFiles(project);
  await L('#message').filter({hasText:'来源摘要一致'}).waitFor();
  assert.equal(await L('#term-list input:checked').count(),2);
  await L('.apply button').click();
  await L('#spec').setInputFiles(jsonFile(spec.toString()+'\n'));
  await L('#message').filter({hasText:'来源摘要不符'}).waitFor();
  assert.equal(await L('#term-list input:checked').count(),0);
  assert.equal((await save('detached')).sourceSha256,null);
  await L('#clear').click();
  await L('#reset').click();await check();
  if(width===1536){
    const result=await p.evaluate(()=>{
      const w=document.querySelector('#windowWidth'),h=document.querySelector('#floorHeight'),s=document.querySelector('#lobbySetback');
      const update=(f,n)=>{f.value=n;f.dispatchEvent(new Event('change'));};
      const seen=new Set();let total=0;
      for(const a of w.options)for(const b of h.options)for(const c of s.options){
        update(w,a.value);update(h,b.value);update(s,c.value);
        for(const i of [0,1,2,3,4]){
          document.getElementById('view-'+i).click();
          const g=document.querySelector('#drawing');
          if(g.dataset.sheet!==String(i)||!g.getBBox().width||/NaN|Infinity|undefined/.test(g.innerHTML))throw Error('Bad view '+i);
          const count=g.querySelectorAll('g.window').length;
          if(count!==[12,0,30,0,0][i])throw Error('Window count '+count);
          const line=g.querySelector('.window line'),rect=g.querySelector('.window rect');
          if(i===0&&line.getAttribute('x2')!==a.value||i===2&&rect.getAttribute('width')!==a.value)throw Error('Width drift');
          seen.add(g.innerHTML);total++;
        }
      }
      return {total,distinct:seen.size};
    });
    assert.equal(result.total,1050);assert(result.distinct>90);console.log(result);
  }
  await ctx.close();console.log('PASS',width,height);
}
(async()=>{
  console.log(out);
  const browser=await chromium.launch({headless:true});
  try{
    for(const size of [[1536,1024],[1366,768],[1024,768],[768,920],[390,844],[320,720]])await test(browser,...size);
    assert.deepEqual(errors,[]);assert.deepEqual(network,[]);
  }finally{await browser.close();}
})().catch(e=>{console.error(e,errors,network);process.exitCode=1;});
