// Anonymous, entirely loopback browser + transport test. TEST_RELEASE can point to an extracted portable package.
'use strict';
const fs=require('node:fs'), path=require('node:path'), os=require('node:os'), http=require('node:http'),
      {spawn}=require('node:child_process'),assert=require('node:assert/strict'),{chromium}=require('playwright');
const root=fs.mkdtempSync(path.resolve(process.argv[2]||os.tmpdir(),'ideas-'));
const app=process.env.TEST_RELEASE?path.resolve(process.env.TEST_RELEASE):path.resolve(__dirname,'..');
const py=process.env.TEST_RELEASE?path.join(app,'runtime','python.exe'):(process.env.DWG_PYTHON||'python');
const log=[],errors=[];
const answers={
  format:'plotnib/questions/1',title:'装配线可调支架',sources:[
    {id:'brief',group:'项目',title:'安装界面',reference:'任务简述',note:'保留原孔位，外廓宽度为 400 mm。',priority:90,suggests:{mount:'fixed'}},
    {id:'inspection',group:'规范',title:'检修空间',reference:'待核实',note:'核实现场维护工具所需空间。',priority:70}
  ],
  questions:[
    {id:'mount',label:'底座安装',type:'choice',options:[{value:'fixed',label:'沿用孔位'},{value:'new',label:'新设底座'}],default:'fixed'},
    {id:'support',label:'承托形式',type:'choice',options:[{value:'plate',label:'平板'},{value:'beam',label:'横梁'},{value:'tri',label:'三角撑'},{value:'module',label:'分体框架'}],default:'plate'},
    {id:'width',type:'number',label:'外廓宽度',unit:'mm',min:400,max:400,step:1,default:400}
  ]
};
const proposals={ideas:[
  {title:'横梁下置',concept:'横梁布置在工作面下方，保留上方装配空间。',tradeoff:'需核对横梁与下方走线的间距。',changes:{support:'beam'}},
  {title:'侧向三角撑',concept:'两侧斜撑分担载荷，中间留出工具通道。',tradeoff:'需核对侧面维保空间。',changes:{support:'tri'}},
  {title:'分体可换框架',concept:'底座保留原孔位，上部支架分成独立可换单元。',tradeoff:'接口增多，需核对装配公差。',changes:{support:'module'}}
]};
const service=http.createServer(async(req,res)=>{
  let data='';req.setEncoding('utf8');for await(const x of req)data+=x;
  const json=JSON.parse(data);log.push(json);
  const input=JSON.parse(json.messages?json.messages[1].content:json.input);
  const obj=input.mode?{message:'仅讨论布局，继续保留现有对象。',operations:[]}:json.messages?answers:proposals;
  const content=JSON.stringify(obj);
  res.setHeader('Content-Type','application/json');
  res.end(JSON.stringify(json.messages?{choices:[{message:{content}}]}:{status:'completed',output:[{type:'message',content:[{type:'output_text',text:content}]}]}));
});
function status(page){return page.evaluate(()=>({url:location.pathname.split('/').pop(),stage:state.stage,revision:state.revision}))}
async function test(browser,url){
  const page=await browser.newPage({viewport:{width:1366,height:900},acceptDownloads:true});
  page.setDefaultTimeout(8500);
  page.on('pageerror',e=>errors.push(e.message));
  page.on('console',m=>{if(m.type()==='error')errors.push(m.text())});
  let approve=true;page.on('dialog',async d=>approve?d.accept():d.dismiss());
  async function shot(name){
    assert.ok(await page.evaluate(()=>document.documentElement.scrollWidth<=innerWidth+1),name+' horizontal overflow');
    assert.ok(await page.locator('#flow').isVisible());
    assert.ok(!await page.locator('vite-error-overlay,nextjs-portal,webpack-dev-server-client-overlay').count());
    await page.screenshot({path:path.join(root,name+'.png')});
  }
  try{
    await page.goto(url+'design');
    await page.waitForSelector('#generalTitle');
    await page.waitForSelector('#ask');
    assert.match(await page.title(),/PlotNib/);
    assert.ok(!(await page.locator('body').innerText()).includes('办公楼'));
    await shot('start');
    await page.click('#modelConnect');
    await page.selectOption('#provider','ollama');
    await page.fill('#modelName','local-test');
    await page.check('#modelCanSample');await page.check('#saveModel');
    await shot('model');
    const [cfg]=await Promise.all([page.waitForEvent('download'),page.click('#saveConnection')]);
    const info=Object.values(JSON.parse(fs.readFileSync(await cfg.path(),'utf8')))[0];
    assert.equal(info.endpoint,'http://127.0.0.1:11434/api/chat');
    assert.deepEqual(info.temperature,[0,2]);
    assert.equal(log.length,0);
    assert.ok(await page.isVisible('#askTemperature'));
    assert.match(await page.innerText('#askCapability'),/local-test/);
    await page.fill('#brief','设计一套装配线可调支架，外廓宽度为 400 mm，保留底座孔位。希望比较多种承托方式。');
    await page.selectOption('#client','opaque');
    assert.equal(await page.isVisible('#askTemperature'),false);
    assert.match(await page.innerText('#askCapability'),/客户端管理/);
    await page.selectOption('#client','modela');await page.fill('#askTemperature','0');
    await page.selectOption('#askAngle','modular');
    assert.equal(await page.isVisible('#askTemperature'),true);
    await page.check('#consent');await page.fill('#askTemperature','0.5');
    assert.equal(await page.isChecked('#consent'),false);
    await page.fill('#askTemperature','0');await page.check('#consent');
    await shot('sampling');
    approve=false;await page.click('#generate');assert.equal(log.length,0);
    approve=true;await page.click('#generate');await page.waitForSelector('[data-key="brief"] select');
    assert.equal(log.length,1);assert.equal(log[0].temperature,0);
    assert.ok(log[0].messages[0].content.includes('模块接口'));
    assert.equal((await status(page)).revision,1);
    await page.selectOption('[data-key="brief"] select','verified');
    await page.click('#next');await page.waitForSelector('#ideaClient');
    assert.equal(await page.locator('[data-vary]').count(),1);
    assert.equal(await page.isChecked('[data-vary=support]'),false);
    await page.check('[data-vary=support]');await page.selectOption('#ideaClient','modelb');
    await page.fill('#ideaTemperature','0.85');
    await page.selectOption('#ideaAngle','service');
    await page.click('details.privacyPreview>summary');
    assert.match(await page.innerText('.reviewData'),/外廓宽度/);
    await page.click('details.privacyPreview>summary');
    await page.setViewportSize({width:390,height:844});
    await page.locator('#explore').evaluate(e=>e.scrollIntoView({block:'center'}));await shot('mobile');
    await page.setViewportSize({width:1366,height:900});
    await page.click('#makeIdeas');
    await page.waitForSelector('#ideaResults');
    assert.equal(log.length,2);assert.equal(log[1].temperature,.85);
    assert.ok(log[1].instructions.includes('检修'));
    const body=JSON.parse(log[1].input);
    assert.equal(body.allowed[0].id,'support');
    assert.deepEqual(body.fixed.map(x=>x.id),['mount','width']);
    assert.deepEqual(Object.keys(body).sort(),['allowed','brief','count','fixed','previous','project']);
    assert.equal(await page.locator('[data-idea]').count(),3);
    assert.equal(await page.isChecked('[name=f-support]>>nth=0'),true);
    await page.click('[data-idea="2"]');await page.click('#ideaReset');
    assert.equal(await page.isChecked('[name=f-support]>>nth=0'),true);
    await page.click('[data-idea="1"]');
    assert.equal(await page.isChecked('[name=f-support]>>nth=2'),true);
    await page.evaluate(()=>window.scrollTo(0,0));
    await shot('ideas');
    await page.click('#next');await page.waitForSelector('#chosenIdea');
    assert.match(await page.innerText('#chosenIdea'),/侧向三角撑/);
    const [download]=await Promise.all([page.waitForEvent('download'),page.click('#exportPlan')]);
    const plan=JSON.parse(fs.readFileSync(await download.path(),'utf8'));
    assert.equal(plan.format,'plotnib/design-brief/1');
    assert.equal(plan.idea.changes.support,'tri');assert.equal(plan.idea.sampling.temperature,.85);
    assert.equal(plan.parameters[2].value,400);
    assert.equal(log.length,2);
    await page.reload();await page.waitForSelector('#chosenIdea');
    assert.equal((await status(page)).stage,2);await shot('chosen');
    assert.deepEqual(errors,[]);
    await page.goto(url);
    await page.waitForSelector('.savedNote');
    await page.click('#giveAI');
    await page.waitForSelector('#liveDialog[open]');
    await page.click('[data-mode="discuss"]');
    await page.selectOption('#lvClient','modela');
    await page.fill('#lvTemperature','0.77');
    await page.click('[data-mode="review"]');
    assert.equal(await page.isVisible('#lvSampling'),false);
    await page.click('[data-mode="discuss"]');
    assert.equal(await page.inputValue('#lvTemperature'),'');
    await page.fill('#lvTemperature','0.6');
    await page.selectOption('#lvReviewer','modelb');
    await page.setViewportSize({width:390,height:844});
    await page.locator('#lvSampling').evaluate(n=>n.scrollIntoView({block:'center'}));
    assert.ok(await page.locator('.lvBody').evaluate(n=>n.scrollWidth<=n.clientWidth+1));
    await page.screenshot({path:path.join(root,'discuss-mobile.png')});
    await page.setViewportSize({width:1366,height:900});
    await page.click('#lvSend');await page.waitForSelector('#lvDetails [data-status="done"]');
    assert.equal(log.length,4);
    assert.equal(log[2].temperature,0.6);
    assert.equal(JSON.parse(log[2].messages[1].content).mode,'discuss');
    assert.equal(JSON.parse(log[3].input).mode,'review');
    assert.ok(!Object.hasOwn(log[3],'temperature'));
    assert.match(await page.innerText('#lvDetails'),/请求温度 0.6/);
    assert.deepEqual(errors,[]);
  }catch(error){
    console.log('client',errors,await page.locator('#notice').textContent(),root);
    await page.screenshot({path:path.join(root,'exception.png')});throw error;
  }finally{await page.close()}
}
(async()=>{
  const browser=await chromium.launch({headless:true,executablePath:process.env.DWG_BROWSER});
  let proc;
  try{
    await new Promise(ok=>service.listen(0,'127.0.0.1',ok));
    const base='http://127.0.0.1:'+service.address().port;
    const cfg=path.join(root,'profiles.json');
    fs.writeFileSync(cfg,JSON.stringify({
      opaque:{label:'普通客户端',argv:[py]},
      modela:{label:'本机测试 · Chat',provider:'chat',model:'demo-chat',endpoint:base+'/v1/chat/completions',temperature:[0,1.2]},
      modelb:{label:'本机测试 · Responses',provider:'responses',model:'demo-responses',endpoint:base+'/v1/responses',temperature:[0,1]}
    }));
    const lesson=path.resolve(__dirname,'../web/lesson');
    proc=spawn(py,['-I','-B','-X','utf8',path.join(app,'tools/live/live.py'),root,
              '--view',path.join(lesson,'view.json'),'--seed',path.join(lesson,'comments.json'),'--clients',cfg],
       {windowsHide:true,stdio:['ignore','pipe','inherit']});
    const url=await new Promise((resolve,reject)=>{
      proc.stdout.once('data',bytes=>resolve(bytes.toString().trim()));
      proc.once('error',reject);proc.once('exit',()=>reject(Error('local app exited')));
    });
    await test(browser,url);console.log('PASS',root);
  }finally{proc?.kill();service.close();await browser.close()}
})().catch(e=>{console.error(e,root);process.exitCode=1});
