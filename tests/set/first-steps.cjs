// Optional browser check. Run against the pinned tutorial, in an isolated offline profile.
'use strict';
const fs=require('node:fs'),path=require('node:path'),{pathToFileURL}=require('node:url');
const {createHash}=require('node:crypto'),assert=require('node:assert/strict');
const {chromium}=require('playwright');
const [file,parent,channel]=process.argv.slice(2);
if(!file||!parent||channel&&channel!=='msedge')throw Error('node tests/set/first-steps.cjs <first-steps.html> <existing output> [msedge]');
const out=fs.mkdtempSync(path.join(path.resolve(parent),'first-use-'));
const url=pathToFileURL(path.resolve(file)).href;
const sha=s=>createHash('sha256').update(s).digest('hex');
const sample=path.resolve(__dirname,'../../web/lesson');
const result=fs.readFileSync(path.join(sample,'edits-generic.json'),'utf8');
const edits=JSON.parse(result);
const report={app:sha(fs.readFileSync(file)),network:[],errors:[],runs:[],tests:[]};
const deviceSizes=[[1528,732],[1366,650],[1151,750],[1024,700],[768,850],[740,820],[390,844],[320,640]];
async function run(browser,width,height){
  const ctx=await browser.newContext({locale:'zh-CN',viewport:{width,height},offline:true,serviceWorkers:'block',acceptDownloads:true});
  await ctx.addInitScript(()=>Object.defineProperty(navigator,'clipboard',{value:{async writeText(v){window.localCopy=v}}}));
  const p=await ctx.newPage(),q=s=>p.locator(s),click=s=>q(s).click(),read=s=>q(s).textContent();
  p.setDefaultTimeout(5600);
  p.on('pageerror',e=>report.errors.push(e.message));
  p.on('console',m=>{if(['error','warning'].includes(m.type()))report.errors.push(m.text().slice(0,100))});
  p.on('request',r=>{if(r.url()!==url&&!/^(blob|data):/.test(r.url()))report.network.push(new URL(r.url()).protocol)});
  const shot=async name=>{
    if([1528,1366,390,320].includes(width))await p.screenshot({path:path.join(out,width+'-'+name+'.png')});
  };
  const frame=()=>p.evaluate(()=>new Promise(r=>requestAnimationFrame(()=>requestAnimationFrame(()=>r()))));
  const visibleAtCenter=e=>{
    const b=e.getBoundingClientRect();
    return e.contains(document.elementFromPoint(b.x+b.width/2,b.y+b.height/2));
  };
  async function plots(){
    await frame();
    return (await q('.surface canvas').evaluateAll(list=>list.map(c=>c.toDataURL()))).map(sha);
  }
  async function readTips(large,selectors){
    const metrics=await q(selectors).evaluateAll(nodes=>{
      const rgb=x=>x.match(/[\d.]+/g).map(Number);
      const lum=a=>a.slice(0,3).reduce((l,c,i)=>{
        const s=c/255;
        return l+[.2126,.7152,.0722][i]*(s<=.04045?s/12.92:((s+.055)/1.055)**2.4);
      },0);
      return nodes.filter(e=>e.getClientRects().length).map(e=>{
        const style=getComputedStyle(e);
        let bg=[255,255,255];
        for(let parent=e;parent;parent=parent.parentElement){
          const color=rgb(getComputedStyle(parent).backgroundColor);
          if(color.length===3||color[3]===1){bg=color;break}
        }
        const a=lum(rgb(style.color)),b=lum(bg);
        return {id:e.id||e.className||e.tagName,size:parseFloat(style.fontSize),
          lines:parseFloat(style.lineHeight)/parseFloat(style.fontSize),
          contrast:(Math.max(a,b)+.05)/(Math.min(a,b)+.05)};
      });
    });
    assert(metrics.length>0,'no reading samples '+selectors);
    for(const m of metrics){
      assert(m.size>=(large?18:15)&&m.lines>=1.49&&m.contrast>=4.5,JSON.stringify(m));
    }
    return {size:Math.min(...metrics.map(m=>m.size)),contrast:+Math.min(...metrics.map(m=>m.contrast)).toFixed(2)};
  }
  const check=async step=>{
    await frame();
    const bad=await p.evaluate(()=>{
      const offenders=[];
      for(const e of document.querySelectorAll('html,.mast,#bar,#work,.tabs,#noteScroll,.introSample,#editsPane,#editGroups,.editCard,#editFoot,.editActions,#handoff[open],.giveButtons,.giveItem,.switchEdit,.status')){
        if(e.clientWidth&&e.scrollWidth>e.clientWidth+1)offenders.push([e.id||e.className,e.scrollWidth,e.clientWidth]);
      }
      for(const [s,t] of [['#noteScroll','.tools'],['#editGroups','#editFoot'],['#surfaces','.status']]){
        const a=document.querySelector(s).getBoundingClientRect(),b=document.querySelector(t).getBoundingClientRect();
        if(b.height&&a.height&&a.bottom>b.top+1)offenders.push([s,t,'overlap']);
      }
      return offenders;
    });
    assert.deepEqual(bad,[],width+' '+step+' '+JSON.stringify(bad));
  };
  async function accept(i){
    const b=q('.acceptEdit').nth(i);
    await b.click();await check('choice '+i);
    assert.equal(await b.getAttribute('aria-pressed'),'true');
    assert(await b.evaluate(visibleAtCenter),'choice should stay visible '+width);
    assert.equal(await q('.chosenFlag:visible').count(),i+1);
    if(width>740)assert(await b.evaluate(e=>{
      const r=e.getBoundingClientRect(),limit=document.getElementById('editFoot').getBoundingClientRect();
      return r.bottom<=limit.top+1&&r.top>=document.getElementById('editGroups').getBoundingClientRect().top-1;
    }),'changed shelf hid current choice '+width);
  }
  async function capture(selector,name){
    const [d]=await Promise.all([p.waitForEvent('download'),click(selector)]);
    const dest=path.join(out,width+'-'+name+'.json');await d.saveAs(dest);
    return fs.readFileSync(dest);
  }
  let step='open';
  try{
    await p.goto(url);await q('#demoApply').waitFor();await check(step);await shot('home');
    assert.equal(await q('#giveAI').count(),1);
    assert.equal(await q('.savedNote').count(),2);
    assert.equal(await q('#draft').isVisible(),false);
    if(width<=740)assert(await q('.compactRead').isVisible());
    const visible=await q('.savedNote p').evaluateAll(nodes=>nodes.filter(n=>{
      const r=n.getBoundingClientRect(),pane=n.closest('#noteScroll').getBoundingClientRect();
      return r.top>=Math.max(pane.top,0)-1&&r.bottom<=Math.min(innerHeight,pane.bottom)+1;
    }).length);
    if(width>=1151){
      assert.equal(visible,2,'both notes visible at desktop size');
      assert(await q('.savedNote .noteActions').last().evaluate(e=>{
        const r=e.getBoundingClientRect(),pane=e.closest('#noteScroll').getBoundingClientRect();
        return r.bottom<=Math.min(innerHeight,pane.bottom)+1;
      }),'the last locate and edit buttons must be fully visible '+width);
    }
    const text='.introSample p,.savedNote p';
    const normal=await readTips(false,text);
    await click('#typeSize');await check('large');
    assert.equal(await q('#typeSize').getAttribute('aria-pressed'),'true');
    const large=await readTips(true,text);
    await shot('large');await click('#giveAI');await q('#giveCopy:enabled').waitFor();
    await readTips(true,'#giveHint,#givePrivacy,.giveItem');await check('large dialog');
    await q('#giveFile').scrollIntoViewIfNeeded();assert(await q('#giveClose').evaluate(visibleAtCenter));
    await click('#giveClose');await click('#typeSize');
    step='sample';
    await click('#demoApply');await q('.acceptEdit').first().waitFor();await check(step);await shot('sample');
    assert.equal(await q('.accepted').count(),0);
    assert(await q('#exportEdits').isDisabled());
    assert(await q('#exportHint').isVisible());
    assert.match(await read('#editGroups'),/示例建议/);
    assert.equal(await q('.surface').count(),2);
    assert.equal(await q('.switchEdit').count(),1);
    assert(await q('.switchEdit').evaluate(visibleAtCenter));
    if(width<=740){
      assert(await q('#jumpEdit').evaluate(visibleAtCenter));
      assert(await q('#previewNote').evaluate(visibleAtCenter));
      assert.match(await read('#previewNote'),/LOBBY/);
      await click('#jumpEdit');assert(await q('.acceptEdit').first().evaluate(visibleAtCenter));
      await q('.seeEdit').first().click();await check('return to drawing');
      assert(await q('#jumpEdit').evaluate(visibleAtCenter));
    }
    const proposed=await plots();
    await q('.switchEdit button').first().click();
    assert.equal(await q('.switchEdit button:first-child[aria-pressed=true]').count(),1);
    const raw=await plots();
    assert(proposed.length===2&&proposed.every((v,i)=>v!==raw[i]),'both views must switch together');
    await q('.switchEdit button').last().click();assert.deepEqual(await plots(),proposed);
    await accept(0);await shot('one');
    assert.match(await read('#exportLabel'),/2 张图/,'one group spans two sheets');
    await click('#typeSize');await check('large choice');
    await readTips(true,'#editIntro,.editNote .noteText,.editCard p');
    assert.equal(await q('.accepted').count(),1);
    await click('#typeSize');await check('normal choice');
    assert(await q('#nextEdit').isVisible());
    if(width===1528){
      await click('#exportEdits');assert.match(await read('#details'),/另有 1 组未选/);
      await click('#no');assert.equal(await q('.accepted').count(),1);
    }
    await click('#nextEdit');assert.equal(await q('.accepted').count(),1);
    assert.equal(await q('.surface').count(),1);
    await accept(1);assert(await q('#nextEdit').isHidden());
    assert.equal(await read('#previewSet'),'预览此图改动');
    assert.match(await q('#editSheet').getAttribute('aria-label'),/不影响下载范围/);
    await click('#previewSet');await check('combined');await shot('combined');
    await q('#editSheet').selectOption('section.dwg');await frame();await shot('section');
    assert.match(await read('#exportLabel'),/2 张图/,'switching the preview must not narrow the selection');
    if(width===1528||width===320){
      await q('.acceptEdit').first().click();await check('desk only');
      assert.match(await read('#exportLabel'),/1 张图/);
      await click('#exportEdits');assert.match(await read('#details'),/plan\.dwg/);
      assert.doesNotMatch(await read('#details'),/section\.dwg/);
      await click('#no');await q('.acceptEdit').first().click();
      await q('#editSheet').selectOption('section.dwg');await frame();
    }
    await click('#exportEdits');assert.match(await read('#details'),/DWGWTAPPLY/);
    assert.equal(await read('#ask'),'下载副本试改清单？');
    assert.match(await read('#details'),/来自示例建议/);assert.doesNotMatch(await read('#details'),/generic/);
    assert.match(await read('#details'),/plan\.dwg/);assert.match(await read('#details'),/section\.dwg/);
    const trial=await capture('#yes','trial');assert(await q('#cadNext').isVisible());
    assert(await q('#exportHint').isHidden());
    const plan=JSON.parse(trial);
    assert.equal(plan.format,'plotnib/trial/1');
    assert.deepEqual(plan.drawings.map(d=>[d.sheet,d.plan.format,d.plan.operations]),[
      ['plan.dwg','plotnib/1',[{op:'setText',handle:'D7',text:'LOBBY'},
        {op:'move',handle:'203',by:[100,0]},{op:'move',handle:'204',by:[100,0]}]],
      ['section.dwg','plotnib/1',[{op:'setText',handle:'B4',text:'LOBBY'}]]
    ]);
    assert.equal(sha(trial),'48ba7486d24623ce1a600cac191c9b4030f00b7085d4640847d3cb02db2e6f86');
    step='own assistant';
    await click('#giveAI');await q('#giveCopy:enabled').waitFor();await check(step);
    assert.equal(await q('[name=giveTask]:checked').inputValue(),'edits');
    assert.match(await read('#giveHint'),/二选一/);
    assert.match(await read('.giveSave'),/关闭网页前/);
    assert.equal(await q('#toast').isVisible(),false);
    assert.match(await read('#giveSummary'),/100 毫米/);assert.match(await read('#giveSummary'),/#D7/);
    await readTips(false,'#giveHint,#givePrivacy,.giveItem');
    assert(!/120 mm/.test(await read('#giveSend')));
    await shot('send');
    await click('#giveCopy');const request=await p.evaluate(()=>window.localCopy);
    assert(request.includes('templates.edits')&&request.includes('第 2 条把桌椅一起向右移 100 毫米'));
    const packet=await capture('#giveFile','handoff');
    const handoff=JSON.parse(packet);
    assert.equal(handoff.format,'plotnib/handoff/1');
    assert.equal(handoff.selection.format,'plotnib/set-selection/1');
    assert.equal(handoff.selection.snapshot,sha(fs.readFileSync(path.join(sample,'view.json'))));
    assert.equal(handoff.selection.commentsSha256,sha(fs.readFileSync(path.join(sample,'comments.json'))));
    assert.equal(handoff.selection.project,plan.project);
    assert.deepEqual(handoff.templates.edits,{...edits,changes:[]});
    assert.equal(sha(packet),'099c13d5b15857de37ad9561d252f6a803416b57b820e40e5687d635c97fff03');
    step='correct errors';
    await click('#giveIn');const input=q('#givePaste');
    const wrong=JSON.parse(result);wrong.changes[0].handle='D8';
    for(const [v,re] of [['只是一段文字',/完整 JSON/],[JSON.stringify(wrong),/第 1 条.*plan\.dwg.*#D8.*#D7/],
        [JSON.stringify({...edits,snapshot:'0'.repeat(64)}),/快照/]]){
      await input.fill(v);assert(await q('#giveStatus').isHidden());
      await click('#giveApply');await q('#giveStatus.bad').waitFor();
      assert.match(await read('#giveStatus'),re);assert.equal(await input.inputValue(),v);
      assert.equal(await q('.accepted').count(),2);
      assert(await q('#giveClose').evaluate(visibleAtCenter),'close button lost '+width);
      await readTips(false,'#giveStatus');
      if(v===JSON.stringify(wrong)){
        assert.equal(await q('#giveStatus .rangeRow').count(),2);
        assert.match(await read('#giveStatus'),/助手误选.*#D8.*仅可修改.*#D7/);
        assert.match(await read('#giveStatus .rangeRow:last-child'),/plan\.dwg #D7\s+section\.dwg #B4/);
        assert(await q('#giveRetry').evaluate(visibleAtCenter));
        await shot('range');await click('#giveRetry');
        const msg=await p.evaluate(()=>window.localCopy);
        assert(msg.includes('templates.edits')&&!msg.includes('D8'));
        assert.match(msg,/第 1 条意见涉及的 2 张图/);
      }
    }
    await input.fill(result);
    await q('#giveUpload').setInputFiles(path.join(sample,'comments.json'));
    await q('#giveStatus.bad').waitFor();assert.equal(await input.inputValue(),result);
    await click('#giveApply');await q('#confirm[open]').waitFor();assert.match(await read('#ask'),/替换示例/);
    await click('#no');assert.equal(await q('.accepted').count(),2);assert.equal(await input.inputValue(),result);
    step='replace';
    if(width===390||width===1366){
      await input.fill('此处保留尚未提交的草稿');
      await q('#giveUpload').setInputFiles(path.join(sample,'edits-generic.json'));
    }else{
      await input.fill('```json\n'+result+'\n```');
      await click('#giveApply');
    }
    await click('#yes');await q('#handoff').waitFor({state:'hidden'});
    assert.equal(await q('.accepted').count(),0);assert.doesNotMatch(await read('#editGroups'),/示例建议/);
    assert.match(await read('#editGroups'),/助手建议/);
    await check('replace');
    step='write';
    await click('#notesTab');await q('.noteActions .edit:not(.locate)').nth(1).click();
    await input.waitFor({state:'hidden'});await q('#opinion').fill('改为暂不移动桌椅，仅核对位置。');
    await shot('editor');await click('#addNote');await check('update');
    assert.equal(await q('#demoApply').isVisible(),false);
    assert.equal(await q('.editCard').count(),0);
    await click('#giveAI');await q('#giveCopy:enabled').waitFor();
    assert.equal(await q('[name=giveTask]:checked').inputValue(),'reply');
    await q('[name=giveTask][value=edits]').check();await click('#giveCopy');
    const changed=await p.evaluate(()=>window.localCopy);
    assert(!changed.includes('第 2 条把桌椅一起向右移 100 毫米'));
    assert(changed.includes('暂不移动桌椅'));
    report.runs.push({width,height,visible,normal,large,trial:sha(trial),handoff:sha(packet)});
    console.log('PASS',width,height);
  }catch(e){
    await p.screenshot({path:path.join(out,'failure.png')}).catch(()=>{});console.error(width,step);throw e;
  }finally{await ctx.close()}
}
(async()=>{
  console.log(out);
  const b=await chromium.launch({headless:true,channel,executablePath:channel?undefined:process.env.LIVE_CHROME,chromiumSandbox:true,args:['--disable-background-networking','--disable-sync','--no-first-run','--host-resolver-rules=MAP * ~NOTFOUND']});
  try{
    report.engine=b.version();
    for(const [w,h] of deviceSizes)await run(b,w,h);
    assert.deepEqual(report.errors,[]);assert.deepEqual(report.network,[]);
    report.tests=['readable selection','normal / large text size and contrast','manual approval','partial export warning','no overlay','combined trial hash',
      'synchronized views','mobile jump and return','reply recovery','selected handle boundary','close on error','bad file keeps input',
      'file import','fenced reply','cancel replacement','demo excluded after user edits'];
    report.pass=true;fs.writeFileSync(path.join(out,'report.json'),JSON.stringify(report,null,2));
  }finally{await b.close()}
})().catch(e=>{console.error(String(e.stack||e).slice(0,1024));process.exitCode=1});
