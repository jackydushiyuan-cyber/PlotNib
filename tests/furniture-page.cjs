// Browser acceptance for a trusted DWGLIBRARY page in a private test folder.
// The two names are exact titles in the operator's copy of a millimetre block library.
'use strict';
const path=require('node:path'),fs=require('node:fs'),{pathToFileURL}=require('node:url');
const assert=require('node:assert/strict'),{chromium}=require('playwright');
const [page,parent,desk,chair]=process.argv.slice(2);
if(!page||!parent||!desk||!chair||desk===chair)throw Error('Usage: furniture-page.cjs <HTML> <out-parent> <desk> <chair>');
const raw=fs.readFileSync(page,'utf8').match(/<script type="application\/json" id="dwg-session">(.+?)<\/script>/s);
const context=JSON.parse(raw[1]);
assert(context.library===true&&context.unit==='Millimeters'&&context.rows.every(r=>r.type==='INSERT'));
const item=name=>{const row=context.rows.find(r=>r.block===name&&r.placement);assert(row,'Missing static reference');return {name,handle:row.h}};
const wanted={format:'plotnib/office-furniture/1',library:context.sha,desk:item(desk),chair:item(chair)};
const out=fs.mkdtempSync(path.join(parent,'desk-page-'));console.log(out);
async function exercise(browser,width,height){
  const c=await browser.newContext({viewport:{width,height},acceptDownloads:true,offline:true});
  const p=await c.newPage();p.setDefaultTimeout(6000);
  const l=k=>p.locator(k),snap=k=>p.screenshot({path:path.join(out,k+'-'+width+'.png')});
  const errors=[];
  p.on('pageerror',e=>errors.push(e.message));
  p.on('console',e=>{if(e.type()==='error')errors.push(e.text())});
  p.on('request',r=>{if(!/^(?:file|blob|data):/.test(r.url()))errors.push(r.url())});
  async function check(){
    assert.deepEqual(await l('#dialog, #info, #seatSlots, #symbolGrid, #dialog button').evaluateAll(nodes=>
      nodes.filter(n=>n.clientWidth&&n.scrollWidth>n.clientWidth+1).map(n=>n.id||n.innerText.slice(0,16))),[]);
    assert(await l('#symbolGrid article').evaluateAll(nodes=>nodes.every(card=>{
      const rect=card.getBoundingClientRect(),pic=card.querySelector('canvas').getBoundingClientRect();
      return pic.width>=100&&pic.top>rect.top&&pic.bottom<=card.querySelector('strong').getBoundingClientRect().top;
    })));
  }
  async function choose(name){
    await l('#symbolQuery').fill(name);
    const exact=l('#symbolGrid article').filter({has:p.getByText(name,{exact:true})}).first();
    await exact.locator('[data-symbol=use]').waitFor();
    await check();
    await exact.locator('[data-symbol=use]').click();
  }
  try{
    await p.goto(pathToFileURL(page).href);
    await l('#symbolGrid article').first().waitFor();await check();
    assert(await l('#seatExport').isDisabled());await snap('desk');
    await l('[data-role=""]').click();await check();
    assert((await l('#symbolCount').innerText()).includes(context.rows.length+' 个实例'));
    await l('#symbolQuery').fill('__not_a_symbol__');assert.equal(await l('#symbolGrid article').count(),0);
    await l('[data-role=desk]').click();await choose(desk);
    assert.equal(await l('[data-role=chair]').getAttribute('aria-pressed'),'true');
    assert(await l('#seatExport').isDisabled());await choose(chair);await snap('selected');
    await p.keyboard.press('Escape');await l('#dialog').waitFor({state:'hidden'});
    await l('[data-do=symbols]').click();
    assert((await l('#seatSlots').innerText()).includes(desk));await check();
    const [download]=await Promise.all([p.waitForEvent('download'),l('#seatExport').click()]);
    const file=path.join(out,'selected-'+width+'.json');
    await download.saveAs(file);
    const body=fs.readFileSync(file);
    assert(body.length<8192);assert.deepEqual(JSON.parse(body),wanted);
    if(width!==1440)assert(body.equals(fs.readFileSync(path.join(out,'selected-1440.json'))));
    assert.deepEqual(errors,[]);console.log('PASS',width,'local selection, roles, thumbnails and minimal manifest');
  }catch(e){await snap('failure');console.log('UI:',errors,await l('#message,#seatHint').allTextContents());throw e}
  finally{await c.close()}
}
(async()=>{
  const browser=await chromium.launch({headless:true});
  try{for(const [w,h] of [[1440,900],[1024,768],[768,940],[390,844],[320,720]])await exercise(browser,w,h)}
  finally{await browser.close()}
})().catch(e=>{console.error(e);process.exitCode=1});
