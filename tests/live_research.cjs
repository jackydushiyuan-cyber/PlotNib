// Exercise the actual local design server. Only the upstream search and AI are fixtures.
'use strict';
const fs=require('node:fs'),path=require('node:path'),os=require('node:os'),http=require('node:http'),
      {spawn}=require('node:child_process'),assert=require('node:assert/strict'),{chromium}=require('playwright');
const root=fs.mkdtempSync(path.resolve(process.argv[2]||os.tmpdir(),'research-'));
const app=process.env.TEST_RELEASE?path.resolve(process.env.TEST_RELEASE):path.resolve(__dirname,'..');
const py=process.env.TEST_RELEASE?path.join(app,'runtime','python.exe'):(process.env.DWG_PYTHON||'python');
const all=[],errors=[];
const brief='项目内部代号 K39。设计可拆卸的检修平台，保留现场安装孔位。';
const query='检修平台 可拆结构与定位接口';
const note='给出拆装顺序和定位面的布置。';
const annotations=[
  {type:'url_citation',title:'检修平台模块的定位与快拆连接',url:'https://parts.example.org/interface',start_index:note.length},
  {type:'url_citation',title:'轻型框架与可更换踏板',url:'https://example.org/frame'},
  {type:'url_citation',title:'不在指定站点',url:'https://otherexample.org/notallowed'}
];
const service=http.createServer(async(req,res)=>{
  let data='';req.setEncoding('utf8');for await(const x of req)data+=x;
  const json=JSON.parse(data);all.push(json);
  let part,output=[];
  if(json.tools){
    output.push({type:'web_search_call',status:'completed'});
    part={type:'output_text',text:note+' [1]',annotations};
  }else{
    const input=JSON.parse(json.input);
    const result=input.fixed?{ideas:[{title:'分体定位',concept:'沿检修侧拆分，同一定位面装回。',tradeoff:'需复核装配间隙。',changes:{q1:'分体'}}]}:
        {title:'检修平台设计',questions:[{label:'平台连接方式',options:['整体','分体','组合']},{label:'还有哪些现场限制？'}]};
    part={type:'output_text',text:JSON.stringify(result)};
  }
  output.push({type:'message',content:[part]});
  res.setHeader('Content-Type','application/json');
  res.end(JSON.stringify({status:'completed',output}));
});
async function test(browser,url){
  const page=await browser.newPage({viewport:{width:1366,height:900},acceptDownloads:true});
  page.setDefaultTimeout(8000);
  page.on('pageerror',e=>errors.push(e.message));
  page.on('console',m=>{if(m.type()==='error')errors.push(m.text())});
  const dialogs=[];let approve=false;
  page.on('dialog',async d=>{dialogs.push(d.message());if(approve)await d.accept();else await d.dismiss()});
  await page.route('**/*',route=>{
    const value=new URL(route.request().url());
    if(value.origin===new URL(url).origin)return route.continue();
    errors.push('Unexpected browser request to '+value.hostname);return route.abort();
  });
  async function shot(name){
    assert.ok(await page.evaluate(()=>document.documentElement.scrollWidth<=innerWidth+1),name+' page overflow');
    assert.ok(await page.locator('#lookupDialog').evaluate(el=>!el.open||el.scrollWidth<=el.clientWidth+1),name+' dialog overflow');
    assert.ok(await page.locator('#lookupDialog').evaluate(el=>!el.open||
      el.querySelector('#refApply').getBoundingClientRect().bottom<=el.getBoundingClientRect().bottom),name+' action obscured');
    await page.screenshot({path:path.join(root,name+'.png')});
  }
  try{
    await page.goto(url);
    await page.waitForSelector('#generalTitle');await page.waitForSelector('#refOpen');
    assert.equal(await page.isVisible('#courseStart'),false);
    if(!await page.isVisible('#brief'))await page.click('#ask>summary');
    assert.equal(await page.inputValue('#askAngle'),'default');
    await page.fill('#brief',brief);await page.selectOption('#client','fake');
    await page.check('#consent');await shot('start');
    await page.click('#refOpen');await page.waitForSelector('#refEngine:enabled');
    assert.equal(await page.inputValue('#refEngine'),'index');
    assert.equal(await page.isVisible('#refSite'),false);
    await page.selectOption('#refEngine','web/fake');
    await page.fill('#refQuery',query);await page.fill('#refSite','example.org');
    await page.click('#refFind');
    assert.equal(all.length,0);assert.equal(dialogs.length,1);
    assert.ok(!dialogs[0].includes('K39'));
    approve=true;await page.click('#refFind');await page.waitForSelector('.refOption input');
    assert.equal(all.length,1);assert.equal(all[0].input,query);
    assert.deepEqual(all[0].tools[0].filters,{allowed_domains:['example.org']});
    assert.ok(!JSON.stringify(all[0]).includes('K39'));assert.ok(!('temperature' in all[0]));
    assert.equal(await page.locator('.refOption').count(),2);
    assert.equal(await page.locator('.refOption input:checked').count(),0);
    await page.fill('#refQuery','快拆 parts.example.org');
    assert.equal(await page.locator('.refOption').count(),1);
    await page.fill('#refQuery','no matching items');
    assert.equal(await page.locator('.refOption').count(),0);
    await page.fill('#refQuery',query);
    assert.equal(await page.locator('.refOption').count(),2);assert.equal(all.length,1);
    await page.click('#refFind');
    await page.waitForFunction(()=>document.querySelector('#refMessage').textContent.includes('缓存命中'));
    assert.equal(all.length,1);
    await page.locator('.refOption input').first().check();await shot('reference');
    await page.setViewportSize({width:390,height:844});await shot('mobile');
    await page.setViewportSize({width:1366,height:900});
    await page.click('#refApply');
    assert.equal(await page.isChecked('#consent'),false);
    assert.equal(await page.inputValue('#brief'),brief);
    assert.match(await page.innerText('#refNotice'),/1 条/);
    await page.check('#consent');await page.click('#generate');
    await page.waitForSelector('.refHistory');
    assert.equal(all.length,2);
    const first=JSON.parse(all[1].input);
    assert.deepEqual(first,{brief,unverified:[{title:annotations[0].title,note}]});
    assert.ok(!all[1].input.includes('example.org'));
    assert.equal(await page.isVisible('#refNotice'),false);
    await page.click('.refHistory>summary');
    assert.equal(await page.locator('.refHistory a').getAttribute('href'),annotations[0].url);
    await page.selectOption('[data-key="requirements"] select','verified');
    await page.click('#next');await page.waitForSelector('#ideaClient');
    assert.equal(await page.locator('input[name="f-q1"]:checked').count(),0);
    await page.locator('input[name="f-q1"]').first().check();
    await page.check('[data-vary="q1"]');await page.selectOption('#ideaClient','fake');
    await shot('parameters');await page.click('#makeIdeas');
    await page.waitForSelector('#ideaResults');
    assert.equal(all.length,3);
    const second=JSON.parse(all[2].input);
    assert.ok(!('unverified' in second));
    assert.deepEqual(second.allowed[0].options,['整体','分体','组合']);
    await page.click('[data-idea="0"]');await page.click('#next');
    await page.waitForSelector('#chosenIdea');assert.equal(await page.isVisible('#refOpen'),false);
    const [download]=await Promise.all([page.waitForEvent('download'),page.click('#exportPlan')]);
    const plan=JSON.parse(fs.readFileSync(await download.path(),'utf8'));
    assert.equal(plan.references.length,1);assert.equal(plan.references[0].url,annotations[0].url);
    assert.equal(plan.references[0].status,'待核');assert.equal(plan.parameters[0].value,'分体');
    assert.ok(plan.holds.length>0);assert.deepEqual(errors,[]);
    await page.reload();await page.waitForSelector('#chosenIdea');assert.equal(all.length,3);
  }catch(e){
    console.log('client',errors,await page.locator('#notice').textContent(),root);
    await page.screenshot({path:path.join(root,'exception.png')});throw e;
  }finally{await page.close()}
}
(async()=>{
  const browser=await chromium.launch({headless:true,executablePath:process.env.DWG_BROWSER});
  let proc;
  try{
    await new Promise(ok=>service.listen(0,'127.0.0.1',ok));
    const endpoint='http://127.0.0.1:'+service.address().port+'/v1/responses';
    const cfg=path.join(root,'profiles.json');
    fs.writeFileSync(cfg,JSON.stringify({fake:{label:'试验助手（本机模拟）',provider:'responses',model:'local-test',endpoint,temperature:[0,1]}}));
    proc=spawn(py,['-I','-B','-X','utf8',path.join(app,'tools/live/live.py'),root,'--design','--clients',cfg],
       {windowsHide:true,stdio:['ignore','pipe','inherit']});
    const url=await new Promise((resolve,reject)=>{
      proc.stdout.once('data',bytes=>resolve(bytes.toString().trim()));
      proc.once('error',reject);proc.once('exit',()=>reject(Error('local app exited')));
    });
    await test(browser,url);console.log('PASS',root);
  }finally{proc?.kill();service.close();await browser.close()}
})().catch(e=>{console.error(e,root);process.exitCode=1});
