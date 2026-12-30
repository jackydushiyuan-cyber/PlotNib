// Optional, local-only test. Use a known-good anonymous DWGOFFICE five-sheet
// DWGSETVIEW export. Keep its screenshots and downloads outside the repository.
'use strict';
const assert = require('node:assert/strict');
const {createHash} = require('node:crypto');
const fs = require('node:fs');
const path = require('node:path');
const {pathToFileURL} = require('node:url');
const {chromium} = require('playwright');

const [input, parent, extra, ...rest] = process.argv.slice(2);
const strict = extra === '--strict-ui';
if (!input || !parent || rest.length || (extra!==undefined && !strict)) {
  throw Error('node tests/set/real-roundtrip.cjs <local Set.html> <existing output parent> [--strict-ui]');
}
const file = path.resolve(input), url = pathToFileURL(file).href;
assert(fs.statSync(file).isFile() && /\.html?$/i.test(file));
assert(fs.statSync(parent).isDirectory());
const out = fs.mkdtempSync(path.join(path.resolve(parent), 'set-roundtrip-'));
const artifact = name => path.join(out, name);
const sha = value => createHash('sha256').update(value).digest('hex');
const html = fs.readFileSync(file, 'utf8');
const snapshot = html.match(/<script type="application\/json" id="set-snapshot">([\s\S]*?)<\/script>/)?.[1];
assert(snapshot && snapshot !== 'null', 'Supply an exported five-sheet page, not a blank template.');
const data = JSON.parse(snapshot), hash = sha(snapshot);
assert.equal(hash, html.match(/<meta name="set-sha256" content="([a-f0-9]{64})">/)?.[1]);
assert.equal(data.format, 'plotnib/set-view/1');
assert.match(data.project, /^[a-f0-9]{64}$/);
assert.match(data.code, /^p[0-9]{4,10}$/);
const sheets = new Map(data.drawings.map(({drawing,version}) => [drawing.name, {drawing,version}]));
const expectedSheets = ['plan','section','front','stair','roof'].map(n => n + '.dwg');
assert.equal(data.drawings.length, 5);
assert.deepEqual([...sheets.keys()].sort(), [...expectedSheets].sort());
const pairs = {
  south:['plan','front'], levels:['section','front'], stairs:['plan','stair'],
  profile:['plan','section'], drain:['roof','section'], pipes:['roof','front'], hatch:['roof','stair'],
  corridor:['plan','section'], lobby:['plan','front']
};
const sizes = [[1536,864],[1366,768],[1024,768],[768,1024],[390,844],[320,640]];
const report = {snapshot:hash, code:data.code, checks:[], views:[], errors:[], network:[], downloads:[], warnings:[]};
const frames = p => p.evaluate(() => new Promise(done => requestAnimationFrame(() => requestAnimationFrame(() => done()))));
const shot = (page,name) => page.screenshot({path:artifact(name+'.png'), animations:'disabled'});

async function open(browser, width, height) {
  const ctx = await browser.newContext({acceptDownloads:true, serviceWorkers:'block', offline:true,
    viewport:{width,height}, deviceScaleFactor:1, reducedMotion:'reduce'});
  const local = link => link===url || /^(blob|data):/.test(link);
  ctx.on('request', req => {
    if (!local(req.url())) report.network.push(new URL(req.url()).protocol);
  });
  await ctx.route('**/*', route => local(route.request().url()) ? route.continue() : route.abort());
  const p = await ctx.newPage();
  p.setDefaultTimeout(6500);
  p.on('pageerror', e => report.errors.push(e.name || 'pageerror'));
  p.on('console', message => {
    if (['warning','error'].includes(message.type())) report.errors.push(message.type());
  });
  await p.goto(url);
  await p.locator('#work').waitFor();
  assert.equal(p.url(),url);
  assert((await p.title()).includes('整套会审 '+data.code));
  assert.match(await p.locator('body').innerText(),/会审意见/);
  assert.equal(await p.locator('vite-error-overlay,nextjs-portal,[data-nextjs-dialog-overlay]').count(),0);
  assert.equal(await p.locator('#code').textContent(),data.code);
  assert.equal(await p.locator('#saved .savedNote').count(),0);
  assert.deepEqual(await p.locator('#files .sheet').evaluateAll(items => items.map(el=>el.dataset.sheet)),expectedSheets);
  assert.equal(await p.locator('#set-snapshot').evaluate(el=>el.textContent).then(sha),hash);
  await frames(p);
  return p;
}

// Require actual paint on both canvases. A selected line uses the review
// viewer's blue stroke. Count opaque and antialiased pixels, excluding pins.
async function geometry(p, pair, highlighted=true) {
  await frames(p);
  const measured = await p.locator('#surfaces .surface').evaluateAll(list => list.map(root => {
    const c = root.querySelector('canvas'), ctx = c.getContext('2d');
    const pixels = ctx.getImageData(0,0,c.width,c.height).data;
    let ink=0, highlight=0;
    for(let i=0;i<pixels.length;i+=4){
      if (pixels[i+3]<64) continue;
      ink++;
      if(pixels[i]>=20 && pixels[i]<=32 && pixels[i+1]>=80 && pixels[i+1]<=92 && pixels[i+2]>=230 && pixels[i+2]<=245) highlight++;
    }
    return {sheet:root.dataset.sheet,selected:root.querySelector('select')?.value,
      width:c.clientWidth,height:c.clientHeight,ink,highlight};
  }));
  assert.deepEqual(measured.map(r=>r.sheet),pair);
  for(const r of measured){
    if (pair.length===2) assert.equal(r.selected,r.sheet);
    assert(r.width>=200 && r.height>=145 && r.ink>=30, 'Missing or undersized '+r.sheet+' canvas');
    if(highlighted) assert(r.highlight>=4, 'No selected geometry painted on '+r.sheet);
  }
  return measured;
}

async function layout(p, width) {
  await frames(p);
  const result = await p.evaluate(() => {
    const root=document.documentElement;
    const boxes=[...document.querySelectorAll('.mast button,#bar button,.tabs button,.tools button,#box')]
      .filter(e=>e.getClientRects().length).map(e=>[e.id,e.getBoundingClientRect()]);
    const outside=boxes.filter(([,r])=>r.left< -1 || r.right>root.clientWidth+1 || r.width<18 || r.height<16).map(([id])=>id);
    const overlap=[];
    for (let i=0;i<boxes.length;i++) for(let j=0;j<i;j++) {
      const [a,r]=boxes[i],[b,s]=boxes[j];
      if(Math.min(r.bottom,s.bottom)>Math.max(r.top,s.top)+1 && Math.min(r.right,s.right)>Math.max(r.left,s.left)+1) overlap.push([a,b]);
    }
    const clipped=['.mast','#bar','#notesPane','#checksPane','#saved','#draft','.tabs','.status']
      .filter(k=>{const x=document.querySelector(k);return x?.clientWidth && x.scrollWidth>x.clientWidth+2});
    return {width:innerWidth,content:root.scrollWidth,overflow:root.scrollWidth-root.clientWidth,outside,overlap,clipped};
  });
  assert.equal(result.width,width);
  assert(result.overflow<=1 && !result.overlap.length && !result.outside.length && !result.clipped.length, JSON.stringify(result));
  return result;
}

async function keyboard(p){
  const canvas=p.locator('.surface canvas').first();
  const zoom=()=>p.locator('#zoom').textContent();
  await canvas.focus();
  await p.keyboard.press('f'); await frames(p);assert.equal(await zoom(),'100%');
  await p.keyboard.press('='); await frames(p);assert.equal(await zoom(),'140%');
  await p.keyboard.press('-'); await frames(p);assert.equal(await zoom(),'100%');
  const pixels=()=>canvas.evaluate(c=>c.toDataURL()).then(sha);
  const home=await pixels();
  await p.keyboard.press('ArrowRight');await frames(p);assert.notEqual(await pixels(),home);
  await p.keyboard.press('f');await frames(p);assert.equal(await pixels(),home);
}

// Older exports retain their bundled UI. Record their usability issues
// independently of data integrity. Use --strict-ui to guard a new template.
async function probe(p,width,stage){
  await frames(p);
  const sample=await p.evaluate(()=>{
    const hit=[];
    for(const el of document.querySelectorAll('#box,#notesTab,#checksTab,#opinion,#addNote')){
      const r=el.getBoundingClientRect(),x=r.left+r.width/2,y=r.top+r.height/2;
      if(r.height && y>=0 && y<innerHeight && document.elementFromPoint(x,y)?.closest('#toast')) hit.push(el.id);
    }
    const a=document.activeElement, chosen=document.querySelector('.savedNote.chosen');
    const r=chosen?.getBoundingClientRect(), pane=document.getElementById('notesPane').getBoundingClientRect();
    const input=document.getElementById('opinion').getBoundingClientRect();
    return {
      hit, lostFocus:a===document.body,
      activeVisible:!!r && r.bottom>Math.max(0,pane.top) && r.top<Math.min(innerHeight,pane.bottom),
      inputVisible:input.top>=-1 && input.bottom<=innerHeight+1
    };
  });
  const warn=issue=>report.warnings.push({width,stage,issue});
  if(sample.hit.length)warn('toast intercepts '+sample.hit.join(','));
  if(stage==='keyboard-locate'){
    if(sample.lostFocus)warn('lost keyboard focus');
    if(!sample.activeVisible)warn('selected comment scrolled out');
  }
  if(stage==='mobile-draft' && !sample.inputVisible)warn('draft editor outside viewport');
}

async function download(p,name) {
  const [d]=await Promise.all([p.waitForEvent('download'),p.locator('#export').click()]);
  assert(d.suggestedFilename().endsWith('.json'));
  await d.saveAs(artifact(name));
  assert.equal(await d.failure(),null);
  const raw=fs.readFileSync(artifact(name));
  assert(raw.length>0 && raw.length<=1048576);
  report.downloads.push({name,sha256:sha(raw),bytes:raw.length});
  return raw;
}

async function write(p) {
  await shot(p,'first-view');
  await keyboard(p);
  await p.locator('#checksTab').press('Enter');
  await p.locator('#runChecks').press('Space');
  const checks=await p.evaluate(()=>globalThis.DwgSetChecks.inspect(JSON.parse(document.getElementById('set-snapshot').textContent)));
  assert.deepEqual(checks.map(r=>r.key),Object.keys(pairs));
  assert.equal(await p.locator('.issue').count(),checks.length);
  assert.equal(await p.locator('.issue.ok').count(),checks.length);
  const expected={format:'plotnib/set-comments/1',project:data.project,code:data.code,snapshot:hash,comments:[]};
  for(const [index,r] of checks.entries()){
    const number=index+1;
    assert.equal(r.status,'ok');
    const pair=r.targets.map(t=>t.sheet);
    assert.deepEqual([...pair].sort(),pairs[r.key].map(n=>n+'.dwg').sort());
    const targets=r.targets.map(({sheet,handles})=>{
      const {drawing,version}=sheets.get(sheet);
      const shown=new Set(drawing.rows.filter(row=>row.parts.length && !drawing.layers.find(l=>l.name===row.layer)?.off)
        .map(row=>row.h.toUpperCase()));
      assert(handles.length>0 && handles.length<=128 && new Set(handles).size===handles.length);
      assert(handles.every(h=>shown.has(h)));
      return {sheet,version,base:drawing.sha,handles};
    });
    await p.locator('#checksTab').click();
    const issue=p.locator('.issue.ok[data-check="'+r.key+'"]');
    assert.equal(await issue.locator('h3').textContent(),r.title);
    await issue.getByRole('button',{name:'定位图元'}).click();
    const paint=await geometry(p,pair);
    assert.equal(await p.locator('#draft .itemMeta').count(),0);
    await issue.getByRole('button',{name:'写入意见'}).click();
    assert.equal(await p.locator('#notesTab').getAttribute('aria-pressed'),'true');
    const entry=p.locator('#opinion'), text=r.title+'（一致）\n'+r.detail;
    assert.equal(await entry.inputValue(),text);
    assert(await entry.evaluate(e=>document.activeElement===e),'Keyboard focus did not reach the draft');
    const rows=await p.locator('#draft .itemMeta').evaluateAll(list=>list.map(e=>e.title));
    assert.equal(rows.length,2);
    for(const [i,t] of targets.entries()){
      assert(rows[i].startsWith(t.sheet));
      assert.deepEqual([...rows[i].matchAll(/#([A-F0-9]+)/g)].map(m=>m[1]),t.handles);
    }
    if(index===0)await shot(p,'draft');
    if(index%2===0) await p.keyboard.press('Control+Enter');
    else await p.locator('#addNote').click();
    assert.equal(await p.locator('#saved .savedNote').count(),number);
    assert.equal(await p.locator('.savedNote.chosen p').textContent(),text);
    assert.equal(await p.locator('#opinion').inputValue(),'');
    expected.comments.push({number,text,targets});
    report.checks.push({key:r.key,counts:targets.map(t=>t.handles.length),paint});
  }
  const raw=await download(p,'comments.json');
  assert.deepEqual(JSON.parse(raw.toString('utf8')),expected);
  assert.equal(expected.comments.flatMap(c=>c.targets).length,2*checks.length);
  return {raw,expected};
}

async function read(p,width,height,{raw,expected}) {
  const initial=await layout(p,width);
  await geometry(p,['plan.dwg'],false);
  await shot(p,'overview-'+width);
  const importFile=async file=>{
    const [chooser]=await Promise.all([p.waitForEvent('filechooser'),p.locator('#import').click()]);
    await chooser.setFiles(file);
  };
  if(width===1536){
    const wrong={...expected,snapshot:hash[0]==='0'?'1'+hash.slice(1):'0'+hash.slice(1)};
    await importFile({name:'wrong.json',mimeType:'application/json',buffer:Buffer.from(JSON.stringify(wrong))});
    await p.locator('#toast').filter({hasText:'其他快照'}).waitFor();
    assert.equal(await p.locator('#saved .savedNote').count(),0);
  }
  await importFile(artifact('comments.json'));
  await p.locator('#toast').filter({hasText:'核对无误，已载入 '+expected.comments.length+' 条意见'}).waitFor();
  assert.equal(await p.locator('#saved .savedNote').count(),expected.comments.length);
  await probe(p,width,'import');
  const details=[];
  for (const c of expected.comments){
    const trigger=p.locator('[title="定位第 '+c.number+' 条意见"]');
    await trigger.scrollIntoViewIfNeeded();
    if(c.number%2)await trigger.press('Enter');else await trigger.click();
    assert.equal(await p.locator('.savedNote.chosen p').textContent(),c.text);
    const result=await geometry(p,c.targets.map(t=>t.sheet));
    details.push(result);
  }
  const double=await layout(p,width);
  if(width>=741)await probe(p,width,'keyboard-locate');
  if(width<400){
    await shot(p,'feedback-'+width);
    await p.locator('#toast').waitFor({state:'hidden'});
  }
  await shot(p,'review-'+width);
  const saved=await download(p,'reimport-'+width+'.json');
  assert(saved.equals(raw),'Download changed after import at width '+width);
  report.views.push({width,height,initial,double,relocated:details.length,canvases:details.at(-1)});
  if(width<400){
    await p.locator('#checksTab').press('Enter');
    await p.locator('#runChecks').press('Enter');
    await p.locator('[data-check="south"]').getByRole('button',{name:'写入意见'}).press('Enter');
    assert.equal(await p.locator('#opinion').inputValue(),expected.comments[0].text);
    await probe(p,width,'mobile-draft');
    await shot(p,'draft-'+width);
  }
}

(async()=>{
  const browser=await chromium.launch({headless:true});
  try{
    report.browser=browser.version();
    const writer=await open(browser,1536,864);
    const result=await write(writer);
    await writer.context().close();
    for(const [width,height] of sizes){
      const reader=await open(browser,width,height);
      try{await read(reader,width,height,result)}
      catch(error){await shot(reader,'failure-'+width);throw error}
      finally{await reader.context().close()}
    }
    assert.deepEqual(report.network,[]);
    assert.deepEqual(report.errors,[]);
    assert.equal(sha(fs.readFileSync(file)),sha(html));
    if(strict)assert.deepEqual(report.warnings,[]);
    if(report.warnings.length)console.warn('UI findings in report.json:',report.warnings.length);
    report.pass=true;
    const n=Object.keys(pairs).length;
    console.log('PASS',n,'checks,',n*2,'targets,',sizes.length,'independent reloads,',sizes.length*n,'relocations, matching bytes:',path.basename(out));
  }finally{
    fs.writeFileSync(artifact('report.json'),JSON.stringify(report,null,2)+'\n');
    await browser.close();
  }
})().catch(error=>{console.error('FAIL',path.basename(out),error);process.exitCode=1});
