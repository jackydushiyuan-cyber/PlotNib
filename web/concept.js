// The browser edits a bounded design brief, never a DWG. Image coordinates stay on the image.
const $=id=>document.getElementById(id), C=ConceptModel;
function node(tag,text,cls){
  const e=document.createElement(tag);if(text!=null)e.textContent=text;if(cls)e.className=cls;return e;
}
function icon(key){
  return '<svg viewBox="0 0 24 24" fill="none" stroke="currentColor" stroke-width="1.8" stroke-linejoin="round" stroke-linecap="round" aria-hidden="true">'+board.icons[key]+'</svg>';
}
for(const e of document.querySelectorAll('[data-icon]'))e.innerHTML=icon(e.dataset.icon);
let timer;
function message(text,error=false){
  clearTimeout(timer);$('toast').hidden=false;$('toast').textContent=text;
  $('toast').classList.toggle('error',error);timer=setTimeout(()=>$('toast').hidden=true,error?7000:3900);
}
function listen(id,fn,event='click'){
  $(id).addEventListener(event,async e=>{try{await fn(e)}catch(err){message(err.message,true)}});
}
function btn(text,fn,cls){
  const el=node('button',text,cls);el.onclick=fn;return el;
}
function download(name,content,type='application/json'){
  const link=node('a');link.download=name;
  const url=URL.createObjectURL(new Blob([typeof content==='string'?content:JSON.stringify(content,null,2)],{type}));
  link.href=url;link.click();setTimeout(()=>URL.revokeObjectURL(url),30000);
}
function dialog(title,...content){
  $('toast').hidden=true;$('dialogTitle').textContent=title;$('body').replaceChildren(...content);
  if(!$('modal').open)$('modal').showModal();
}
function close(){$('modal').close()}
listen('close',close);
async function copy(value,what){
  try{await navigator.clipboard.writeText(value);message(what+'已复制。')}
  catch{
    const area=node('textarea');area.value=value;area.readOnly=true;area.rows=9;
    dialog('复制'+what,node('p','浏览器未开放剪贴板，请手动复制下方文字。'),area);area.select();
  }
}
const initial=C.validate({format:'plotnib/office-brief/1',windowWidth:1800,floorHeight:3600,lobbySetback:1500,sourceSha256:null,entries:[]});
const columns=[
  ['entry','入口位置',[-1,0,1],['左移一跨','居中','右移一跨']],
  ['canopy','雨棚宽度',[2900,4200]],['paired','上层窗组',[false,true],['独立窗','两窗一组']],
  ['windowWidth','窗宽',[1500,1600,1700,1800,1900,2000,2100]],
  ['floorHeight','层高',[3360,3600,3840]],['lobbySetback','门厅退距',[900,1000,1100,1200,1300,1400,1500,1600,1700,1800]]
];
const same=(a,b)=>JSON.stringify(a)===JSON.stringify(b);
const title=b=>['左侧入口','居中入口','右侧入口'][1+b.entry];
const defaultLocks=['windowWidth','floorHeight','lobbySetback'];
const baseOptions=[initial,{...initial,entry:-1,canopy:4200,paired:true},{...initial,canopy:4200,paired:true}];
let current=initial,locks=new Set(defaultLocks),options=baseOptions.slice(),pins=[],pending=[],marking=false,ref=board.ref;
let parent=null,historyList=[],custom=null,loading=false,view=null;
const originalImage=$('reference').src;
function makeTask(){
  if(loading)throw Error('请等待参考图读取完成。');
  return C.task(current,[...locks],$('note').value,pins,ref);
}
const showValue=(col,v)=>col[3]?col[3][col[2].indexOf(v)]:v+' mm';
function diff(before,after){
  return columns.filter(([k])=>before[k]!==after[k]).map(c=>c[1]+'　'+showValue(c,before[c[0]])+' → '+showValue(c,after[c[0]]));
}
function selectPhoto(photo){
  $('photo').setAttribute('aria-pressed',photo);$('draft').setAttribute('aria-pressed',!photo);
  $('imageArea').hidden=$('imageTools').hidden=!photo;$('sheets').hidden=photo;
  if(!photo){markMode(false);renderSheet(current)}
}
function renderSheet(b){
  if(!view)view=new OfficeView(board.geometry);
  const n=(b.entry+1)*4+(b.canopy===4200?2:0)+Number(b.paired);
  view.data.cases=board.geometry.alternatives[n];view.set(b.windowWidth,b.floorHeight,b.lobbySetback);
}
function selectSide(ai){
  $('paramsTab').setAttribute('aria-pressed',!ai);$('aiTab').setAttribute('aria-pressed',ai);
  $('params').hidden=ai;$('assistant').hidden=!ai;
}
listen('photo',()=>selectPhoto(true));listen('draft',()=>selectPhoto(false));
listen('paramsTab',()=>selectSide(false));listen('aiTab',()=>selectSide(true));
listen('toAI',()=>{selectSide(true);$('note').focus()});
// Thumbnail is a schematic based on the six validated values. Full views use the CAD table.
function thumbnail(b){
  let svg='<svg aria-hidden="true" viewBox="0 0 304 212"><rect x="4" y="4" width="296" height="202" fill="#e6eeea" stroke="#5b7776" stroke-width="4"/>';
  const x=152+48*b.entry,w=b.windowWidth/100;
  for(let j=0;j<5;j++){
    const y=j*39+15;
    if(j<4&&b.paired)for(let i=0;i<3;i++)svg+='<rect x="'+(32+i*96)+'" y="'+y+'" width="48" height="21" fill="#9badab"/>';
    for(let i=0;i<6;i++)svg+='<rect x="'+(32+i*48-w/2)+'" y="'+y+'" width="'+w+'" height="21" fill="#496b6a"/>';
  }
  return svg+'<rect x="'+(x-11)+'" y="174" width="22" height="32" fill="#b04a29"/><rect x="'+(x-b.canopy/200)+'" y="163" width="'+b.canopy/100+'" height="8" fill="#cc6035"/></svg>';
}
function drawOptions(){
  $('options').replaceChildren();
  const seen=[];
  for(const opt of options){
    const b=C.validate({...opt,...Object.fromEntries([...locks].map(k=>[k,current[k]]))});
    if(seen.some(v=>same(v,b)))continue;
    const id=String.fromCharCode(65+seen.length);seen.push(b);
    const button=btn('',()=>{setBrief(b);selectPhoto(false)},'option');
    button.setAttribute('aria-pressed',same(b,current));
    button.title=columns.map(c=>c[1]+' '+showValue(c,b[c[0]])).join(' · ');
    const line=node('span');line.append(node('strong',id+'  '+title(b)),node('small',(b.paired?'成组':'独立')+'窗 · '+b.canopy));
    button.innerHTML=thumbnail(b);button.append(line);
    $('options').append(button);
  }
}
function makeFields(){
  for(const [key,name,values,labels] of columns){
    const wrap=node('div',null,'field'),label=node('label',name),select=node('select');
    select.id=key;label.htmlFor=key;
    values.forEach((v,i)=>select.add(new Option(labels?labels[i]:String(v),String(v))));
    select.onchange=()=>{setBrief({...current,[key]:values[select.selectedIndex]});selectPhoto(false)};
    const lock=btn('',()=>{locks.has(key)?locks.delete(key):locks.add(key);sync()},'flat');
    lock.id=key+'Lock';
    wrap.append(label,select,lock);$(labels||key==='canopy'?'facade':'dimensions').append(wrap);
  }
}
function setBrief(b){
  current=C.validate(b);sync();
}
function sync(){
  for(const [key,name] of columns){
    const lock=$(key+'Lock'),frozen=locks.has(key);
    $(key).value=String(current[key]);$(key).disabled=frozen;
    lock.setAttribute('aria-pressed',frozen);lock.title=(frozen?'解锁':'锁定')+name;
    lock.setAttribute('aria-label',lock.title);lock.innerHTML=icon(frozen?'Lock':'Unlock');
  }
  $('height').textContent='屋面 +'+(current.floorHeight*5/1000).toFixed(3)+' m';
  $('headline').textContent=title(current)+' / '+(current.paired?'两窗一组':'独立窗');
  $('provenance').textContent=current.sourceSha256?'沿用 '+current.entries.length+' 条来源。调整窗宽后请回规范工作台复核。':'';
  $('pending').hidden=!pending.length;
  $('pending').replaceChildren(node('h2','待核事项'),...pending.map(t=>node('p',t)));
  $('count').textContent=historyList.length||'';
  drawOptions();if(!$('sheets').hidden)renderSheet(current);
}
function generate(random){
  if(random)$('seed').value=String(crypto.getRandomValues(new Uint32Array(1))[0]).slice(-6);
  const opts=C.variants(current,[...locks],$('seed').value,3);
  if(!opts.length)throw Error('条件全部锁定，请解锁至少一个参数。');
  options=opts;drawOptions();selectPhoto(false);
  message('生成了 '+opts.length+' 个备选，点击下方方案看五张图。');
}
listen('generate',()=>generate(false));listen('shuffle',()=>generate(true));
listen('seed',e=>{if(e.key==='Enter')generate(false)},'keydown');
function markMode(on){
  marking=on;$('picture').classList.toggle('marking',on);$('mark').setAttribute('aria-pressed',on);
  $('mark').lastChild.nodeValue=on?'取消标记':'标记位置';
}
function drawPins(){
  $('pins').replaceChildren();$('notes').replaceChildren();
  pins.forEach((p,i)=>{
    const dot=node('span',String(i+1),'pin');dot.style.left=p.x*100+'%';dot.style.top=p.y*100+'%';$('pins').append(dot);
    const row=node('div',null,'row');row.append(node('span',(i+1)+'　'+p.text),btn('移除',()=>{pins.splice(i,1);drawPins()},'flat'));
    $('notes').append(row);
  });
}
listen('mark',()=>{markMode(!marking);if(marking)message('点选参考图中的一个位置，写下想法。')});
listen('picture',e=>{
  if(!marking||loading)return;
  if(pins.length>=32)throw Error('最多可标记 32 处。');
  const rect=$('picture').getBoundingClientRect();
  const pos=(px,n)=>Math.max(0,Math.min(1,Math.round(10000*px/n)/10000));
  const x=pos(e.clientX-rect.left,rect.width),y=pos(e.clientY-rect.top,rect.height);
  const input=node('input');input.maxLength=300;input.placeholder='例如：入口保持在中间';
  const add=btn('添加标记',()=>{if(!input.value.trim())return input.focus();pins.push({x,y,text:input.value.trim()});close();drawPins();markMode(false);selectSide(true)},'primary full');
  input.onkeydown=k=>{if(k.key==='Enter'&&!k.isComposing)add.click()};
  dialog('这里想怎么改？',input,add);input.focus();
});
function putImage(image){
  custom=image;ref=image?image.hash:board.ref;
  $('reference').src=image?image.url:originalImage;
  $('picture').style.setProperty('--ratio',image?image.ratio:1.5);
  $('reference').alt=image?'本机导入的意向图':'左 A 居中入口，右 B 偏置入口';
  $('imageName').textContent=image?'本机参考图 · 不参与测量':'AI 意向图 · 仅作参考';
  $('sample').hidden=!image;markMode(false);selectPhoto(true);
}
function changeImage(image){
  if((image?.hash||board.ref)===ref)return;
  const use=()=>{close();pins=[];drawPins();putImage(image)};
  if(pins.length)dialog('更换参考图',node('p','旧图上的标记将移除。需要保留时，请先留存方案。'),btn('确认更换',use,'primary full'));
  else use();
}
listen('upload',()=>$('imageFile').click());listen('sample',()=>changeImage(null));
listen('imageFile',async()=>{
  const f=$('imageFile').files[0];$('imageFile').value='';if(!f||loading)return;
  if(!['image/jpeg','image/png','image/webp'].includes(f.type)||f.size>12*1024*1024)throw Error('请使用 12 MB 以内的 PNG、JPEG 或 WebP。');
  loading=true;
  let url;
  try{
    const raw=await f.arrayBuffer(),sha=await crypto.subtle.digest('SHA-256',raw);
    const hash=Array.from(new Uint8Array(sha),v=>v.toString(16).padStart(2,'0')).join('');
    url=URL.createObjectURL(f);const img=new Image();img.src=url;await img.decode();
    if(img.naturalWidth*img.naturalHeight>30000000)throw Error('参考图过大，请使用 3000 万像素以内的图像。');
    const data=await new Promise((resolve,reject)=>{
      const reader=new FileReader();reader.onerror=()=>reject(Error('参考图读取失败。'));reader.onload=()=>resolve(reader.result);reader.readAsDataURL(f);
    });
    changeImage({hash,ratio:img.naturalWidth/img.naturalHeight,url:data});
  }finally{if(url)URL.revokeObjectURL(url);loading=false}
},'change');

function renderPrompt(){
  return '请调用你可用的生图工具，用所附立面线稿作为几何参考，生成一张供讨论的效果图。'
    +'只按建筑轮廓和洞口位置表现，去除尺寸和图名。若无法生图请明确说明。\n'+C.prompt(current);
}
listen('prompt',e=>{e.preventDefault();return copy(renderPrompt(),'生图提示词')});
listen('render',()=>{
  const controls=node('div',null,'row');
  controls.append(btn('下载立面线稿',()=>{close();selectPhoto(false);view.show(2);$('outline').click()}),
    btn('复制生图请求',()=>{close();copy(renderPrompt(),'生图请求')},'primary'));
  dialog('让助手生成效果图',
    node('p','1　下载当前方案的主立面，复制下方请求。\n2　把线稿和请求发给支持生图的助手。\n3　用“换图”载入结果，再标记想调整的地方。'),
    node('p',renderPrompt(),'help'),controls);
});
listen('copyTask',()=>copy(JSON.stringify(makeTask(),null,2),'任务'));
listen('downloadTask',()=>download('concept-task.json',makeTask()));
listen('example',()=>{
  const t=makeTask(),changes={};
  for(const key of ['canopy','paired']){
    const next=t.options[key]?.find(v=>v!==current[key]);
    if(next!==undefined)changes[key]=next;
  }
  $('response').value=JSON.stringify({...t.template,changes,pending:['示例意见：外墙颜色需另行确认。']},null,2);
  message('已填入本机示例，预览后再决定是否采用。');
});
function parse(text,integers=true){
  if(!text.trim()||text.length>256*1024)throw Error('请提供 256 KiB 以内的 JSON。');
  return winCriteria.parseJson(text.replace(/^\ufeff/,''),integers);
}
function snapshot(){
  return {format:'plotnib/concept-record/1',task:makeTask(),pending:pending.slice(),seed:$('seed').value};
}
function save(label,record=snapshot()){
  if(historyList.length>=100)throw Error('已达 100 条记录。请先下载需要的方案。');
  const number=historyList.length+1;
  historyList.push({number,parent,label,record,image:custom});
  parent=number;$('count').textContent=number;
}
listen('save',()=>{save('手动留存');message('已留存在本页。关闭网页前可在“方案记录”中下载。')});
function resetBrief(b,baseLocks=defaultLocks){
  locks=new Set(baseLocks);
  current=C.validate(b);
  options=[current,...C.variants(current,[...locks],$('seed').value,2)];
  $('response').value='';sync();drawPins();selectPhoto(false);selectSide(false);
}
function restore(record,img,number){
  const t=record.task;
  parent=number;pending=record.pending.slice();pins=t.pins.slice();$('note').value=t.note;
  $('seed').value=record.seed;putImage(img);
  resetBrief(t.base,t.locks);close();
}
listen('versions',()=>{
  const content=[node('p','记录仅保留在本页。下载后可重新导入，外部图片需单独保留。','help')];
  for(const v of historyList.slice().reverse()){
    const t=v.record.task,row=node('div',null,'row logrow'),text=node('span','#'+v.number+' '+v.label+' · '+title(t.base));
    text.append(node('small',(v.parent?'来自 #'+v.parent+'　':'')+'雨棚 '+t.base.canopy+'　'+(t.base.paired?'成组窗':'独立窗')+'　'+v.record.pending.length+' 项待核'));
    row.append(text,btn('下载',()=>download('concept-'+v.number+'.json',v.record)),btn('恢复',()=>restore(v.record,v.image,v.number)));
    content.push(row);
  }
  const add=btn('留存当前方案',()=>{try{save('手动留存');close();message('已留存方案 #'+parent)}catch(err){close();message(err.message,true)}},'primary full');
  dialog('方案记录',...content,add);
});
function preview(response){
  const t=makeTask(),result=C.apply(t,response),old=current,after=result.brief;
  const unresolved=[...new Set([...pending,...result.pending])];
  if(unresolved.length>32)throw Error('累计待核事项超过 32 项，请先下载记录并分批处理。');
  if(historyList.length>98)throw Error('记录已满，请先下载当前方案。');
  const list=diff(old,after),change=node('div');
  for(const row of list)change.append(node('p',row));
  const waiting=node('div');
  for(const text of result.pending)waiting.append(node('p','待核 · '+text));
  const freeze=on=>{
    for(const el of document.querySelectorAll('#options,.choices,.heading,#versions,#import,#export'))el.inert=on;
    $('paramsTab').disabled=$('aiTab').disabled=on;
  };
  const viewNew=btn('查看新立面',()=>{
    close();selectPhoto(false);view.active=2;renderSheet(after);
    $('headline').textContent='预览建议 / '+title(after);
    $('params').hidden=$('assistant').hidden=true;
    const panel=node('section');panel.id='proposal';
    const finish=accept=>{
      panel.remove();freeze(false);
      if(accept){
        save('建议前');pending=unresolved;
        current=after;save('采用建议');$('response').value='';selectSide(false);message('已保留修改前后两版，主稿未变。');
      }else selectSide(true);
      sync();renderSheet(current);
    };
    freeze(true);
    const controls=node('div',null,'row bottom');
    controls.append(btn('放弃',()=>finish(false)),btn('采用建议',()=>finish(true),'primary'));
    const compare=btn('按原方案查看',()=>{
      const isNew=compare.textContent==='按原方案查看';
      renderSheet(isNew?old:after);compare.textContent=isNew?'按建议查看':'按原方案查看';
      $('headline').textContent=isNew?'原方案 / '+title(old):'预览建议 / '+title(after);
    },'full');
    panel.append(node('h2','核对建议'),change,waiting,compare,node('p','可以切换图纸查看。采用后另存一版。','help'),controls);
    $('pending').before(panel);
  },'primary full');
  dialog('核对助手建议',change,waiting,node('p','尚未修改当前方案。','help'),viewNew);
}
listen('preview',()=>preview(parse($('response').value)));
listen('import',()=>$('file').click());
listen('file',async()=>{
  const file=$('file').files[0];$('file').value='';if(!file)return;
  if(!file.size||file.size>262144)throw Error('请输入 256 KiB 以内的参数、任务、建议或方案记录。');
  const raw=await file.text(),v=parse(raw,false);
  if(v?.format==='plotnib/concept-proposal/1'){selectSide(true);$('response').value=raw;preview(parse(raw));return}
  let record,img=custom;
  if(v?.format==='plotnib/concept-record/1'||v?.format==='plotnib/concept-task/1'){
    const data=v.format==='plotnib/concept-record/1'?v:{task:v,pending:[],seed:'2608'};
    const a=data.task,t=C.task(a.base,a.locks,a.note,a.pins,a.ref);
    if(a.id!==t.id||a.format!==t.format||typeof data.seed!=='string'||data.seed.length>32||
      !Array.isArray(data.pending)||data.pending.length>32||data.pending.some(v=>typeof v!=='string'||!v.trim()||v.length>300))
      throw Error('记录内容不一致，请使用原始方案记录。');
    if(t.ref===board.ref)img=null;
    else if(t.ref!==ref)throw Error('请先切换到这份任务对应的参考图，再导入记录。');
    record={task:t,pending:data.pending,seed:data.seed,format:'plotnib/concept-record/1'};
  }else{
    if(file.size>32768)throw Error('CAD 参数文件上限为 32 KiB。');
    record={format:'plotnib/concept-record/1',task:C.task(C.validate(parse(raw)),defaultLocks,'',[],ref),pending:[],seed:'2608'};
  }
  if(historyList.length>98)throw Error('方案记录已满，请先留存需要的版本。');
  dialog('导入方案',node('p',title(record.task.base)+' · 雨棚 '+record.task.base.canopy+' mm。导入时会先留存当前设置和标记。'),
    btn('确认导入',()=>{save('导入前');restore(record,img,null);save('导入');message('已导入方案，可继续修改。')},'primary full'));
},'change');
listen('export',()=>{
  const details=columns.map(c=>c[1]+'　'+showValue(c,current[c[0]])).join('\n');
  const items=[node('p',details),node('p','在 PlotNib 中输入 DWGOFFICE，导入参数后选择父目录，确认新建五张独立 DWG。','help')];
  if(current.sourceSha256)items.push(node('p','已保留规范来源，请复核修改后的取值。'));
  if(pending.length)items.push(node('p','还有 '+pending.length+' 项待核，未写入 CAD 参数。请另存方案记录。'));
  items.push(btn('下载参数 JSON',()=>{download('office-brief-v2.json',C.validate(current));close()},'primary full'));
  dialog('导出 CAD 参数',...items);
});
listen('outline',async()=>{
  const svg=$('drawing').cloneNode(true),r=view.full;
  svg.setAttribute('viewBox',[r.x,r.y,r.w,r.h].join(' '));
  const width=2000,height=Math.round(width*r.h/r.w);
  svg.setAttribute('width',width);svg.setAttribute('height',height);
  const style=document.createElementNS('http://www.w3.org/2000/svg','style');
  style.textContent='.model{stroke:#193436;stroke-width:1.6;fill:none}.model :is(line,path,rect,circle){vector-effect:non-scaling-stroke}.model .l1{stroke-width:3}.model text{fill:#193436;stroke:none;font-family:Arial;text-anchor:middle;dominant-baseline:central}';
  svg.prepend(style);
  const img=new Image();img.src='data:image/svg+xml;charset=utf-8,'+encodeURIComponent(new XMLSerializer().serializeToString(svg));await img.decode();
  const canvas=node('canvas');canvas.width=width;canvas.height=height;
  const ctx=canvas.getContext('2d');ctx.fillStyle='#fff';ctx.fillRect(0,0,width,height);ctx.drawImage(img,0,0);
  const a=node('a');a.href=canvas.toDataURL('image/png');a.download='drawing-'+(Number(svg.dataset.sheet)+1)+'.png';a.click();
});
makeFields();sync();
