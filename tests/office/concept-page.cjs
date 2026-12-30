// Run with Playwright, optionally setting DWG_BROWSER to a local Chromium executable.
'use strict';
const path=require('node:path'),fs=require('node:fs'),os=require('node:os'),assert=require('node:assert/strict');
const {pathToFileURL}=require('node:url'),{chromium}=require('playwright');
const page=path.resolve(__dirname,'../../build/concept.html');
const out=fs.mkdtempSync(path.join(process.argv[2]||os.tmpdir(),'concept-test-'));
console.log(out);
async function run(browser,width,height){
  const ctx=await browser.newContext({offline:true,viewport:{width,height},acceptDownloads:true});
  const p=await ctx.newPage();p.setDefaultTimeout(4800);
  const errors=[],L=sel=>p.locator(sel),click=sel=>L(sel).click();
  p.on('pageerror',e=>errors.push(e.message));
  p.on('console',e=>{if(e.type()==='error')errors.push(e.text())});
  p.on('request',r=>{if(!/^(file|blob|data):/.test(r.url()))errors.push(r.url())});
  async function save(sel,name){
    const ready=p.waitForEvent('download');await click(sel);const d=await ready;
    const f=path.join(out,width+'-'+name);await d.saveAs(f);return f;
  }
  const shot=name=>p.screenshot({path:path.join(out,width+'-'+name+'.png'),fullPage:true});
  const fits=async()=>assert.equal(await p.evaluate(()=>document.documentElement.scrollWidth<=innerWidth),true);
  try{
    await p.goto(pathToFileURL(page).href);await L('#reference').evaluate(img=>img.decode());
    assert.equal(await L('.option').count(),3);await fits();await shot('start');
    await click('#mark');await L('#picture').click({position:{x:65,y:90}});
    await L('dialog input').fill('参考右侧窗组');await click('dialog .primary');
    assert.equal(await L('.pin').count(),1);
    await L('#note').fill('入口居中，雨棚放宽到 4200 毫米，二至五层窗户两两一组。外墙浅色。');
    const packet=JSON.parse(fs.readFileSync(await save('#downloadTask','task.json')));
    assert.equal(packet.pins.length,1);assert.equal(packet.ref.length,64);assert(!JSON.stringify(packet).includes('data:image'));
    await click('#example');const response=JSON.parse(await L('#response').inputValue());
    assert.equal(response.id,packet.id);
    await L('#note').fill('新的意见');await click('#preview');
    assert.match(await L('#toast').innerText(),/不符/);
    await L('#note').fill(packet.note);await click('#preview');await click('dialog .primary');
    await L('#proposal').waitFor();await shot('preview');await click('#proposal .full');await click('#proposal .full');
    await click('#proposal .primary');
    assert.equal(await L('#count').textContent(),'2');assert.equal(await L('#canopy').inputValue(),'4200');
    await click('#export');const result=JSON.parse(fs.readFileSync(await save('dialog .primary','brief.json')));
    assert.deepEqual(result,{...packet.base,canopy:4200,paired:true});
    const picture=await save('#outline','line.png');assert(fs.statSync(picture).size>2500);
    await click('#versions');const record=await save('.logrow:first-of-type button:first-of-type','saved.json');
    await L('.logrow').last().locator('button').last().click();assert.equal(await L('#canopy').inputValue(),'2900');
    await L('#file').setInputFiles(record);await click('dialog .primary');
    assert.equal(await L('#canopy').inputValue(),'4200');
    await L('#entry').selectOption('-1');await click('#entryLock');await click('#generate');
    await L('.option').first().click();assert.equal(await L('#entry').inputValue(),'-1');
    for(let i=0;i<5;i++){await click('#view-'+i);assert.equal(await L('#drawing').getAttribute('data-sheet'),String(i));}
    await click('#view-0');await fits();await shot('plan');
    await click('#photo');await L('#imageFile').setInputFiles(picture);await click('dialog .primary');
    await L('#sample').waitFor();await click('#aiTab');await click('#preview');
    assert.equal(await L('#pins span').count(),0);
    await click('#sample');await click('#render');
    assert.match(await L('#body').innerText(),/第 3 轴/);
    const wire=await save('#body .row button:first-child','render.png');
    assert(fs.statSync(wire).size>2500);assert.equal(await L('#drawing').getAttribute('data-sheet'),'2');
    await fits();assert.deepEqual(errors,[]);
    console.log('PASS',width,height);
  }catch(e){
    console.error(errors,await L('#toast').textContent());await shot('failed');throw e;
  }finally{await ctx.close()}
}
(async()=>{
 const browser=await chromium.launch({executablePath:process.env.DWG_BROWSER,headless:true});
 try{for(const size of [[1440,960],[390,844],[1024,768]])await run(browser,...size)}
 finally{await browser.close()}
})().catch(e=>{console.error(e);process.exitCode=1});
