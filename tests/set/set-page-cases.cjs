// Optional offline Playwright checks. Supply an empty page from web/set-view.py
// and an existing temporary parent. No drawing or external network is needed.
'use strict';
const {chromium}=require('playwright'),assert=require('node:assert/strict');
const fs=require('node:fs'),path=require('node:path'),{pathToFileURL}=require('node:url');
const {createHash}=require('node:crypto');
const [file,parent]=process.argv.slice(2);
if(!file||!parent)throw Error('node set-page-cases.cjs <blank set-view HTML> <out-parent>');
const template=fs.readFileSync(file,'utf8'),out=fs.mkdtempSync(path.join(parent,'set-cases-'));
const pin='name="set-sha256" content=""',slot='id="set-snapshot">null';
assert(template.includes(pin)&&template.includes(slot),'Expected blank set-view HTML');
const long='长名测试'+'中英文混合 Drawing '.repeat(14)+'.dwg';
function sheet(name,version){
  const rows=[];
  function add(h,type,part,layer='0'){
    rows.push({h,type,layer,parts:[part],partial:false,locked:false});
  }
  add('11','LWPOLYLINE',[0,0,0,1000,0,1000,1000,0,1000,0,0]);
  add('A1','LINE',[0,100,500,900,500]);add('A2','LINE',[0,100,300,900,300]);
  add('A3','CIRCLE',[1,500,700,110]);add('A4','LINE',[0,100,700,900,700],'off');
  add('E4','MTEXT',[4,500,120,30,0,'第一行\n第二行\n图纸 & <文字>',1,2,1]);
  return {version,drawing:{format:'dwg-context/1',name,sha:String(version).repeat(64),unit:'Millimeters',rows,
    layers:[{name:'0',off:false},{name:'off',off:true}],selected:[],incomplete:0}};
}
const raw=JSON.stringify({format:'plotnib/set-view/1',project:'a'.repeat(64),code:'p0007',
  drawings:[sheet('Alpha.dwg',1),sheet('Beta.dwg',5),sheet(long,8)]})
  .replace(/</g,'\\u003c').replace(/>/g,'\\u003e').replace(/&/g,'\\u0026');
const hash=createHash('sha256').update(raw).digest('hex'),fixture=path.join(out,'cases.html');
fs.writeFileSync(fixture,template.replace(pin,'name="set-sha256" content="'+hash+'"').replace(slot,'id="set-snapshot">'+raw));
const errors=[],failures=[];
async function exercise(browser){
  const ctx=await browser.newContext({offline:true,acceptDownloads:true,viewport:{width:1280,height:740}});
  const p=await ctx.newPage();p.setDefaultTimeout(4000);
  p.on('pageerror',e=>errors.push(e.message));
  p.on('console',e=>{if(e.type()==='error')errors.push(e.text())});
  p.on('request',r=>{if(!/^(file|blob|data):/.test(r.url()))errors.push(r.url())});
  const stalePage=path.join(out,'stale.html');
  fs.writeFileSync(stalePage,fs.readFileSync(fixture,'utf8').replace('Alpha.dwg','Changed.dwg'));
  await p.goto(pathToFileURL(stalePage).href);
  await p.locator('#loading').filter({hasText:'不一致'}).waitFor();
  for(const id of ['#giveAI','#export'])assert(await p.locator(id).isDisabled());
  assert(await p.locator('#work').isHidden());
  const url=pathToFileURL(fixture).href;
  await p.goto(url);await p.locator('#work').waitFor();
  assert.equal(p.url(),url);assert.match(await p.title(),/p0007/);
  const q=s=>p.locator(s),canvas=i=>q('.surface canvas').nth(i);
  await q('#giveAI').click();
  assert.match(await q('#toast').textContent(),/会审意见/);
  assert(await q('#handoff').isHidden());
  const shot=s=>p.screenshot({path:path.join(out,s+'.png')});
  async function pick(i,y,key){
    const b=await canvas(i).boundingBox(),scale=.926*Math.min(b.width,b.height)/1000;
    if(key)await p.keyboard.down(key);
    await p.mouse.click(b.x+b.width/2,b.y+b.height/2+(500-y)*scale);
    if(key)await p.keyboard.up(key);
    return q('#draft .itemMeta').evaluateAll(a=>a.map(v=>v.title));
  }
  async function save(t){await q('#opinion').fill(t);await q('#addNote').click()}
  async function packet(){
    const wait=p.waitForEvent('download');await q('#export').click();
    return JSON.parse(fs.readFileSync(await (await wait).path(),'utf8'));
  }
  await pick(0,500);await save('先检查这一条');
  const extend=await pick(0,300,'Shift');
  await shot('extend');
  if(extend.length!==1||!extend[0].endsWith('#A2')||extend[0].includes('#A1'))failures.push('selection inherited a saved pin');
  await pick(0,500);await save('同一个位置');
  await q('[title="定位第 1 条意见"]').click();
  await shot('pin-first');
  // The centre line is the only selected geometry. The first active pin
  // must cover the second inactive one, even when the boxes are identical.
  const active=await canvas(0).evaluate(c=>{
    const pixels=c.getContext('2d').getImageData(c.width/2-17,c.height/2-46,34,45).data;
    let count=0;
    for(let i=0;i<pixels.length;i+=4)
      if(pixels[i]===0&&pixels[i+1]===108&&pixels[i+2]===97&&pixels[i+3]===255)count++;
    return count;
  });
  if(active<150)failures.push('selected pin 1 obscured by pin 2');
  await q('#compare').click();await pick(0,500);await pick(1,500);
  const text='跨图同号校核 🟢\n</script><em id=bad>非标记</em>\n'+'门窗节点 Drawing '.repeat(12).trim();
  await save(text);const saved=await packet();
  assert.equal(saved.comments[2].text,text);assert.equal(await q('#bad').count(),0);
  const pair=saved.comments[2].targets.map(t=>[t.sheet,t.version,t.base,t.handles]).sort();
  assert.deepEqual(pair,[['Alpha.dwg',1,'1'.repeat(64),['A1']],['Beta.dwg',5,'5'.repeat(64),['A1']]]);
  const stale=JSON.parse(JSON.stringify(saved));stale.comments[2].targets[0].version+=1;
  await q('#input').setInputFiles({name:'bad.json',mimeType:'application/json',buffer:Buffer.from(JSON.stringify(stale))});
  await p.getByText('图纸版本或摘要不同',{exact:false}).waitFor();
  assert.deepEqual(await packet(),saved);
  await q('#compare').click();await q('button.sheet').nth(2).click();await shot('long');
  const limits=await p.evaluate(()=>[document.body,document.querySelector('#bar')].map(e=>[e.clientWidth,e.scrollWidth]));
  const c=await canvas(0).boundingBox(),side=await q('aside').boundingBox();
  if(limits.some(([a,b])=>b>a+1)||c.x+c.width>side.x+1)failures.push('long drawing name overlaps sidebar');
  else {await pick(0,500);await save('长图名仍可定位');await shot('long-saved')}
  await ctx.close();assert.deepEqual(errors,[]);assert.deepEqual(failures,[]);
}
(async()=>{
  const browser=await chromium.launch({headless:true});
  try{console.log(out);await exercise(browser);console.log('PASS offline set-page cases')}
  finally{await browser.close()}
})().catch(e=>{console.error(e);process.exitCode=1});
