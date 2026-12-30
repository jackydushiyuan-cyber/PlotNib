// Supply a trusted, local DWGSETVIEW HTML export. The routed test never calls a model or writes a drawing.
'use strict';
const fs=require('node:fs');
const path=require('node:path');
const assert=require('node:assert/strict');
const {chromium}=require('playwright');
const [input,out]=process.argv.slice(2);
if(!input) throw Error('node tests/live_panel.cjs <export.html> [screenshot-directory]');
const html=fs.readFileSync(input,'utf8');
const script=name=>fs.readFileSync(path.join(__dirname,'../tools/live/',name),'utf8');
const snap=JSON.parse(html.match(/id="set-snapshot">([\s\S]*?)<\/script>/)[1]);
const pin=html.match(/name="set-sha256" content="([0-9a-f]{64})"/)[1];
const {drawing:d,version}=snap.drawings[0];
const rows=d.rows.filter(r=>r.type==='INSERT'&&r.parts.length&&!r.guard&&!r.partial);
assert(rows.length>=2,'Please supply a known-good export with at least two visible blocks');
const comments=rows.slice(0,2).map((r,i)=>({
  number:i+1,text:'向右移动100毫米',targets:[{sheet:d.name,version,base:d.sha,handles:[r.h]}]
}));
const packet={format:'plotnib/set-comments/1',code:snap.code,project:snap.project,snapshot:pin,comments};
const fixture=html.replace("connect-src 'none'","connect-src 'self'")
  .replace("const open=by('giveAI');","window.dwgLiveComments=()=>{const text=packet();return text?(getBytes()?new TextDecoder().decode(getBytes()):text):'';}; const open=by('giveAI');")
  .replace('</body>',()=>'<style>'+script('panel.css')+'</style><script>'+script('panel.js')+'</script></body>');
const api={
  clients:[{id:'local',label:'本机快捷操作',external:false},{id:'codex',label:'Codex CLI',external:true},{id:'agy',label:'agy CLI',external:true}],
  symbols:[{id:'sample',label:'普通蹲便器'}],jobs:[]
};
const calls=[],errors=[];
const origin='http://127.0.0.1:12345/session/';
(async()=>{
  const browser=await chromium.launch({headless:true,executablePath:process.env.LIVE_CHROME || undefined});
  try{
    const page=await browser.newPage({viewport:{width:1366,height:768}});
    page.setDefaultTimeout(5000);
    page.on('pageerror',err=>errors.push(err.message));
    page.on('console',msg=>{if(msg.type()==='error') errors.push(msg.text())});
    await page.route('**/*',async route=>{
      const req=route.request();
      if(req.url()===origin) return route.fulfill({body:fixture,contentType:'text/html;charset=utf-8'});
      if(req.url()===origin+'live-state')return route.fulfill({json:api});
      if(req.url()!==origin+'live-action') return route.abort();
      const body=req.postDataJSON();
      assert.equal(req.headers()['x-plotnib'],'1');
      calls.push(body);
      const job={id:'id'+calls.length,mode:body.mode || 'edit',client:body.client||'local',reviewer:body.reviewer||'',
        goal:body.goal || comments[0].text,targets:comments[0].targets,parent:body.id||'',status:'running',message:'模拟执行',changes:[],files:[]};
      api.jobs.unshift(job);
      return route.fulfill({json:job});
    });
    const shot=async name=>{if(out)await page.screenshot({path:path.join(out,name+'.png')})};
    const flat=async control=>assert(await page.locator(control).evaluate(n=>n.scrollWidth<=n.clientWidth+1),'Horizontal overflow: '+control);
    await page.goto(origin);
    await page.waitForSelector('#work');
    await page.locator('#input').setInputFiles({name:'example.json',mimeType:'application/json',buffer:Buffer.from(JSON.stringify(packet))});
    await page.waitForSelector('.savedNote');
    assert.match(await page.title(),/PlotNib/);
    await page.fill('#noteQuery','not-in-our-fixture');
    assert.equal(await page.locator('.savedNote:visible').count(),0);
    await page.click('#giveAI');
    await page.waitForSelector('#liveDialog[open]');
    assert.equal(await page.locator('.lvPick input:checked').count(),2,'Display filtering must not silently change handoff scope');
    assert(await page.isVisible('.lens canvas'));
    assert.equal(await page.inputValue('#lvClient'),'codex');
    assert.equal(await page.inputValue('#lvReviewer'),'');
    assert.match(await page.textContent('#lvPrivacy'),/外部/);
    await shot('submit');
    await page.click('[data-mode="review"]');
    assert(!await page.isVisible('#lvSymbolLabel'));
    await page.click('[data-mode="discuss"]');
    await page.click('[data-mode="edit"]');
    await page.selectOption('#lvClient','local');
    await page.selectOption('#lvSymbol','sample');
    await page.locator('#lvSelection input').first().uncheck();
    await page.click('#lvSend');
    await page.waitForSelector('[data-status=running]');
    const selected=JSON.parse(calls[0].comments);
    assert.deepEqual(selected.comments,[{...comments[1],number:1}]);
    assert.equal(calls[0].mode,'edit');
    assert.equal(calls[0].symbol,'sample');
    const geometry={before:[[0,2,2,3],[2,3,2,2]],after:[[0,2,1,1],[1,1,3,0]]};
    Object.assign(api.jobs[0],{status:'done',output:'示例工作副本',message:'模拟已完成',
      changes:rows.slice(0,2).map(r=>({sheet:d.name,handle:r.h,before:'普通图块',after:'新图块',geometry})),
      files:[{name:d.name,url:'download/1'},{name:'illegal-url',url:'https://example.invalid/'},{name:'illegal-url',url:'../other'}]});
    await page.waitForSelector('.lvDiff');
    assert.equal(await page.locator('.lvDiff canvas').count(),4);
    await page.click('#lvTogether');
    assert.equal(await page.textContent('.lensTarget'),'2 个图元');
    await page.selectOption('.lensBar select',{index:1});
    assert.equal(await page.textContent('.lensTarget'),'参考');
    await page.click('.lensLegend button');
    assert.equal(await page.textContent('.lensTarget'),'2 个图元');
    await page.click('.lvActions .primary');
    assert.equal(calls.length,1);
    assert(await page.locator('.lvMeta').evaluate(el=>el.open));
    await page.click('#lvNext');
    assert.equal(await page.textContent('.lensTarget'),'#'+rows[1].h);
    await page.click('.lensLegend button:last-of-type');
    assert.equal(await page.textContent('.lensLegend [aria-pressed=true]'),'修改后');
    await page.click('#lvPrev');
    assert.equal(await page.textContent('.lvIndex'),'1 / 2');
    assert.equal(await page.locator('.lvOutput a').count(),1);
    for(const width of [1366,1024,768,390,320]){
      await page.setViewportSize({width,height:768});
      await flat('.mast');
      await flat('.lvBody');
      if(width===1366||width===390)await shot('done-'+width);
    }
    await page.locator('.lvDiff input').first().uncheck();
    await page.keyboard.press('Escape');
    assert.equal(await page.locator('.lens').count(),0);
    await page.click('#liveJobs');
    assert.equal(await page.locator('.lvDiff input:checked').count(),1);
    await page.click('.lvActions .primary');
    await page.waitForFunction(()=>document.querySelector('#lvList').value==='id2');
    assert.deepEqual(calls[1],{action:'accept',id:'id1',indices:[1]});
    await page.selectOption('#lvList','id1');
    await page.click('.lvActions .lvOutline');
    await page.waitForFunction(()=>document.querySelector('#lvList').value==='id3');
    assert.deepEqual(calls[2],{action:'undo',id:'id1'});
    await page.selectOption('#lvList','id1');
    await page.click('#lvDetails>.lvRow .lvOutline');
    await page.selectOption('#lvClient','agy');
    await page.selectOption('#lvReviewer','codex');
    await page.fill('#lvGoal','调整方案');
    await page.click('#lvSend');
    await page.waitForFunction(()=>document.querySelector('#lvList').value==='id4');
    assert.deepEqual(calls[3],{action:'resume',id:'id1',client:'agy',reviewer:'codex',symbol:'',goal:'调整方案'});
    await page.click('#lvClose');
    await page.click('#giveAI');
    await flat('.lvBody');
    await page.click('#lvManual');
    await page.waitForSelector('#handoff[open]');
    await page.click('#giveClose');
    assert.deepEqual(errors,[]);
    console.log('OK: connected comments, mode choice, opt-in review, polling, geometry, URL limits, accept, undo, client switch, manual fallback, 5 viewport widths.');
  } finally {await browser.close()}
})().catch(e=>{console.error(e,errors);process.exitCode=1});
