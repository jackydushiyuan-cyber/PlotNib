// Share the plugin's existing single-file, no-network delivery model.
const byId=id=>document.getElementById(id);
function textNode(tag,value){
  const el=document.createElement(tag);
  el.textContent=value;return el;
}
function notice(value='',error=false){
  const box=byId('message');box.textContent=value;
  box.hidden=!value;box.classList.toggle('error',error);
}
function glyph(name){
  return '<svg viewBox="0 0 24 24" fill="none" stroke="currentColor" stroke-width="1.85" stroke-linecap="round" stroke-linejoin="round" aria-hidden="true">'+glyphs[name]+'</svg>';
}
for(const i of document.querySelectorAll('[data-glyph]'))i.innerHTML=glyph(i.dataset.glyph);

const orderedCases=Object.keys(officeGeometry.cases).map(k=>k.split('/').map(Number));
const defaults=officeBriefMake(1800,3600,1500);
const fields=['windowWidth','floorHeight','lobbySetback'].map((id,index)=>{
  const label=document.createElement('label'),field=document.createElement('span');
  field.className='value';
  const select=document.createElement('select');select.id=id;
  const values=[...new Set(orderedCases.map(v=>v[index]))].sort((a,b)=>a-b);
  for(const n of values)select.add(new Option(String(n),String(n)));
  const name=['窗宽','层高','门厅退距'][index];
  select.setAttribute('aria-label',name+'（mm）');
  const icon=document.createElement('i');icon.innerHTML=glyph('ChevronDown');
  field.append(select,textNode('span','mm'),icon);label.append(name,field);
  byId('fields').append(label);return select;
});
const view=new OfficeView(officeGeometry);
const rules=new OfficeRules(()=>Number(fields[0].value),n=>{fields[0].value=String(n);draw();});
function current(){
  return officeBriefMake(...fields.map(f=>Number(f.value)),rules.reference?.sha??null,rules.reference?.ids??[]);
}
function draw(){
  const {windowWidth:w,floorHeight:h,lobbySetback:s}=current();
  view.set(w,h,s);
  byId('roof').textContent=(h*5/1000).toFixed(3)+' m';
  byId('rise').textContent=(h/24)+' mm';
}
function use(brief){
  fields.forEach(f=>{f.value=String(brief[f.id]);});
  rules.reset(brief);draw();
}
let sequence=0;
function busy(value){
  for(const id of ['load','save','import-spec','clear'])byId(id).disabled=value;
  for(const f of fields)f.disabled=value;
  byId('terms').inert=value;
}
for(const f of fields)f.onchange=()=>{
  notice();
  if(f===fields[0]){
    if(rules.reference)notice('已改用手选窗宽。重新确认规范建议后才会记录关联。');
    rules.manual();
  }
  draw();
  if(f===fields[2]&&view.active!==0)view.show(0);
};
function reset(){
  sequence++;busy(false);use(defaults);view.show(2);view.fit();notice();
  for(const id of ['brief','spec'])byId(id).value='';
}
byId('reset').onclick=reset;
byId('save').onclick=()=>{
  const blob=new Blob([JSON.stringify(current())],{type:'application/json'});
  const url=URL.createObjectURL(blob),a=document.createElement('a');
  a.href=url;a.download='office-brief.json';document.body.append(a);a.click();a.remove();
  setTimeout(()=>URL.revokeObjectURL(url),30000);
  notice('已请求下载 office-brief.json。回到 CAD 输入 DWGOFFICE，导入参数后选择保存位置。');
};
function receive(button,id,project){
  const input=byId(id);
  byId(button).onclick=()=>input.click();
  input.onchange=async()=>{
    const file=input.files?.[0];input.value='';
    if(!file)return;
    const token=++sequence;
    busy(true);notice('正在本机核对文件…');
    try{
      if(!(file.size>0&&file.size<=(project?24*1024*1024:32768)))throw Error('size');
      const bytes=await file.arrayBuffer();
      if(token!==sequence)return;
      if(project){
        const data=await winSpec(bytes);
        if(token===sequence)rules.load(data);
      }else{
        // Preserve any BOM for the strict duplicate-BOM check.
        const brief=officeBriefRead(new TextDecoder('utf-8',{fatal:true,ignoreBOM:true}).decode(bytes));
        use(brief);view.fit();
        notice('已载入参数。'+(brief.sourceSha256?'如需核对原条目，请导入对应的规范项目。':'参数文件未附规范来源。'));
      }
    }catch{
      if(token!==sequence)return;
      if(project){
        rules.reset();
        notice(globalThis.crypto?.subtle?.digest?
          '请导入规范工作台导出的 spec-project/1 JSON，文件不超过 24 MiB。上次参考已清除。':
          '当前浏览器环境无法在本机校验文件摘要，请用新版浏览器打开本地页面。上次参考已清除。',true);
      }else notice('参数文件无效，请选择由起步页或配套工具生成的 JSON，文件不超过 32 KiB。原参数已保留。',true);
    }finally{if(token===sequence)busy(false);}
  };
}
receive('load','brief',false);
receive('import-spec','spec',true);
reset();
