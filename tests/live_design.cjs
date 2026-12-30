// Offline end-to-end check. DWG_PYTHON and DWG_BROWSER may specify local executables.
const fs=require('node:fs'),path=require('node:path'),assert=require('node:assert/strict');
const {spawn,execFileSync}=require('node:child_process'),{chromium}=require('playwright');
const root=fs.mkdtempSync(path.join(process.argv[2]||require('node:os').tmpdir(),'design-'));
const script=path.resolve(__dirname,'../tools/live/design.py');
const py=process.env.DWG_PYTHON||'python',args=['-I','-B','-X','utf8',script,'--root',root,'--office-demo'];
function provide(...command){
  return JSON.parse(execFileSync(py,[...args,...command],{windowsHide:true,encoding:'utf8'}));
}
function put(name,content){const file=path.join(root,name);fs.writeFileSync(file,content);return file}
async function run(url,browser){
  const page=await browser.newPage({viewport:{width:1280,height:840}}),errors=[];
  page.setDefaultTimeout(6500);
  page.on('pageerror',e=>errors.push(e.message));
  page.on('console',m=>{if(m.type()==='error')errors.push(m.text())});
  page.on('dialog',d=>d.accept());
  const shot=name=>page.screenshot({path:path.join(root,name+'.png'),fullPage:true});
  const next=async step=>{
    await page.click('#next');
    await page.waitForFunction(i=>state.stage===i,step);
  };
  await page.goto(url);
  await page.waitForSelector('[data-key] select');
  assert.match(await page.title(),/PlotNib/);
  assert.equal(await page.locator('#ask').count(),0);
  assert.equal(await page.locator('#rail button[aria-current=step]').getAttribute('aria-label'),'规范与任务书');
  await page.click('#history');await page.waitForSelector('#logs[open]');
  await page.click('#closeLog');await page.waitForSelector('#logs',{state:'hidden'});
  await shot('a');
  await page.setViewportSize({width:375,height:790});
  await shot('mobile');
  assert(await page.evaluate(()=>document.documentElement.scrollWidth===innerWidth));
  const search=page.getByRole('searchbox',{name:'搜索设计依据'});
  await search.fill('立面分格');await search.press('Enter');
  assert.equal(await page.locator('[data-key]:visible').count(),1);
  assert.equal(await page.evaluate(()=>dirty),false);
  await page.selectOption('[data-key=facade] select','verified');
  await page.click('#onlyPending');
  assert.equal(await page.locator('[data-key]:visible').count(),0);
  assert.match(await page.locator('.empty').textContent(),/没有匹配/);
  await search.fill('');
  assert.equal(await page.locator('[data-key]:visible').count(),2);
  await page.click('#allSources');
  assert.equal(await page.locator('[data-key=facade] select').inputValue(),'verified');
  assert.match(await page.locator('#saveState').textContent(),/未确认/);
  assert.equal(await page.evaluate(()=>state.stage),0);
  await page.setViewportSize({width:1280,height:840});
  for(const select of await page.locator('[data-key] select').all())await select.selectOption('verified');
  const priority=page.locator('[data-key=facade] input');
  await priority.fill('92');await priority.press('Tab');
  assert.equal(await page.locator('.card').first().getAttribute('data-key'),'facade');
  await next(1);await shot('b');
  await next(2);
  assert.equal(provide('status').answers.windowWidth,2100);
  const data=Buffer.from('iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAQAAAC1HAwCAAAAC0lEQVR42mNk+A8AAQUBAScY42YAAAAASUVORK5CYII=','base64');
  const png=put('concept.png',data);
  provide('image','--rev','2',png);await page.click('#refresh');
  await page.waitForSelector('img');await next(3);
  assert.equal(provide('office','--rev','4').format,'plotnib/office-brief/2');
  const dwg=put('test.dwg','AC1027-header-only-test');
  provide('cad','--rev','4',dwg);await page.click('#refresh');await next(4);
  const rows=['规范','课设'].map(group=>({group,status:'待核',title:'测试',evidence:'测试数据'}));
  provide('audit','--rev','6',put('report.json',JSON.stringify(rows)));await page.click('#refresh');
  await next(5);
  await page.selectOption('#flow select','closed');await next(6);
  provide('delivery','--rev','9',dwg);await page.click('#refresh');
  await page.check('#flow input[type=checkbox]');await next(7);
  await page.reload();await page.waitForSelector('h1');
  assert.equal(await page.locator('h1').textContent(),'草稿已归档');
  await page.locator('button[aria-label="设计参数"]').click();
  await page.waitForFunction(()=>state.stage===1);
  assert.deepEqual(provide('status').reports,{});
  assert.deepEqual(errors,[]);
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
    await run(url,browser);console.log('PASS',root);
  }finally{proc.kill();await browser.close()}
})().catch(e=>{console.error(e,root);process.exitCode=1});
