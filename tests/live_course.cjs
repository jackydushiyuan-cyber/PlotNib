// Use a temporary, private project with no CAD client or model calls.
const fs=require('node:fs'),path=require('node:path'),assert=require('node:assert/strict');
const {spawn,execFileSync}=require('node:child_process'),{chromium}=require('playwright');
const root=fs.mkdtempSync(path.join(process.argv[2]||require('node:os').tmpdir(),'course-'));
const script=path.resolve(__dirname,'../tools/live/design.py');
const py=process.env.DWG_PYTHON||'python',args=['-I','-B','-X','utf8',script,'--root',root];
const read=(...cmd)=>JSON.parse(execFileSync(py,[...args,...cmd],{windowsHide:true,encoding:'utf8'}));
async function test(url,browser){
  const page=await browser.newPage({viewport:{width:1366,height:900}}),errors=[];
  page.setDefaultTimeout(9000);
  page.on('pageerror',e=>errors.push(e.message));
  page.on('console',m=>{if(m.type()==='error')errors.push(m.text())});
  page.on('dialog',d=>d.accept());
  const shot=async name=>{
    assert.equal(await page.evaluate(()=>document.documentElement.scrollWidth<=innerWidth+2),true,name);
    await page.screenshot({path:path.join(root,name+'.png')})
  };
  const next=async n=>{await page.click('#next');await page.waitForFunction(i=>state.stage===i,n)};
  const ready=n=>page.waitForFunction(count=>!document.querySelector('#next').disabled&&document.querySelectorAll('[data-candidate]').length===count,n);
  try{
    await page.goto(url);
    await page.click('#templates>summary');await page.click('#courseStart');
    await page.waitForFunction(()=>!!state.course);
    await shot('start');
    await next(1);
    assert.ok(await page.isDisabled('#next'));
    await page.locator('input[name=f-parity]').nth(1).check();
    await ready(4);
    await page.click('[data-lock=grid]');
    assert.ok(await page.isDisabled('select[data-value=grid]'));
    await page.click('#compareCourse');await ready(4);
    await page.locator('#courseControls').evaluate(e=>e.scrollIntoView());
    await shot('desktop');
    const seed=await page.locator('#courseSeed').inputValue();
    const ids=()=>page.locator('[data-candidate]').evaluateAll(items=>items.slice(1).map(n=>n.dataset.variant));
    const first=await ids();
    await page.click('[data-candidate="1"]');
    await page.click('#rerollCourse');await ready(4);
    assert.equal(await page.locator('#courseSeed').inputValue(),seed);
    assert.equal(new Set([...first,...await ids()]).size,6);
    await page.click('#undoCourse');await ready(4);
    assert.equal(await page.locator('#courseSeed').inputValue(),seed);
    assert.deepEqual(await ids(),first);
    assert.equal(await page.locator('[data-candidate="1"]').getAttribute('aria-pressed'),'true');
    await page.click('#newCourseSeed');await ready(4);
    assert.notEqual(await page.locator('#courseSeed').inputValue(),seed);
    await page.click('#undoCourse');await ready(4);
    assert.deepEqual(await ids(),first);
    for(const k of ['program','windows','ramp','hatch'])await page.uncheck('[data-scope='+k+']');
    await page.click('#compareCourse');await ready(3);
    assert.ok(await page.isDisabled('#rerollCourse'));
    await page.setViewportSize({width:390,height:844});
    await page.locator('#courseControls').evaluate(e=>e.scrollIntoView());await shot('mobile');
    await page.locator('.study .candidates').evaluate(e=>e.scrollIntoView());await shot('options');
    await page.click('[data-candidate="1"]');await page.click('#zoomCourse');
    await page.waitForSelector('.planZoom[open] canvas.expanded');
    await page.locator('.planZoom button').first().click();await shot('zoom');
    await page.keyboard.press('Escape');await next(2);
    const state1=read('status');
    assert.deepEqual(state1.picked.changes,['desks']);assert.deepEqual(state1.picked.locks,['grid']);
    await page.setViewportSize({width:1366,height:900});
    await page.click('#rail button[aria-label=设计参数]');await ready(3);
    assert.ok(await page.isDisabled('select[data-value=grid]'));
    assert.equal(await page.inputValue('select[data-value=desks]'),state1.picked.values.desks);
    await next(2);
    const s2=read('status');
    // A test image is only a workflow fixture, never published as an approved concept.
    read('image','--rev',String(s2.revision),path.join(root,'desktop.png'));
    await page.click('#refresh');await page.waitForSelector('#flow img');
    await next(3);
    await shot('handoff');
    await page.getByText('填写本次草图的图签（选填）').click();
    await page.fill('input[data-title=COLLEGE]','测试学院');
    await page.fill('input[data-title=STUDENT_ID]','00000002');
    for(const kind of ['draft','plan','architecture','structure']){
      const pending=page.waitForEvent('download');
      await page.locator('[data-export='+kind+']').click();
      const dl=await pending;
      const data=JSON.parse(fs.readFileSync(await dl.path(),'utf8'));
      assert.equal(JSON.stringify(data).includes('测试学院'),kind==='draft');
      if(kind==='draft'||kind==='plan')assert.equal(data.sheets.length,5);
      else assert.equal(data.discipline,kind)
    }
    const names=['首层平面图','1-1剖面图','主入口立面图','楼梯间平面详图','屋顶排水图'];
    const files=names.map((n,i)=>{
      const file=path.join(root,'建施-0'+(i+1)+'_'+n+'.dwg');
      fs.writeFileSync(file,'AC1027 fixture '+i);
      return file
    });
    read('cad','--rev',String(read('status').revision),...files);
    await page.click('#refresh');await page.waitForSelector('details.limits');
    await page.click('details.limits summary');
    for(const el of (await page.locator('[data-sheet]').all()).slice(1))await el.uncheck();
    await page.fill('.annotation textarea','只调整首层楼梯索引位置');
    await page.getByText('退回给助手修改',{exact:true}).click();
    await page.waitForFunction(()=>state.reservedSheets?.length===4);
    const revised=read('status');
    assert.deepEqual(revised.request.sheets,[path.basename(files[0])]);
    assert.deepEqual(errors,[]);
  }catch(e){
    console.error(errors,await page.locator('#notice').innerText().catch(()=>''),root);
    await page.screenshot({path:path.join(root,'exception.png')});throw e
  }
}
(async()=>{
  const browser=await chromium.launch({headless:true,executablePath:process.env.DWG_BROWSER});
  const proc=spawn(py,[...args,'serve'],{windowsHide:true,stdio:['ignore','pipe','inherit']});
  try{
    const url=await new Promise((resolve,reject)=>{
      proc.stdout.once('data',bytes=>resolve(bytes.toString().trim()));
      proc.once('error',reject);
      proc.once('exit',()=>reject(Error('server exited')));
    });
    await test(url,browser);console.log('PASS',root);
  }finally{proc.kill();await browser.close()}
})().catch(e=>{console.error(e,root);process.exitCode=1});
